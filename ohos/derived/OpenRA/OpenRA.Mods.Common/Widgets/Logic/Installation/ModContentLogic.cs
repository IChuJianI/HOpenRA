#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using OpenRA.FileSystem;
using OpenRA.Widgets;
using FS = OpenRA.FileSystem.FileSystem;

namespace OpenRA.Mods.Common.Widgets.Logic
{
	public class ModContentLogic : ChromeLogic
	{
		[ObjectCreator.UseCtor]
		public ModContentLogic(ModData modData)
		{
			var content = modData.GetOrCreate<ModContent>();
			var mod = Game.Mods[content.Mod];
			if (!IsModInstalled(content))
			{
				var widgetArgs = new WidgetArgs
				{
					{ "continueLoading", () => Game.RunAfterTick(() => Game.InitializeMod(mod, new Arguments())) },
					{ "content", content },
				};

				Ui.OpenWindow("CONTENT_PROMPT_PANEL", widgetArgs);
			}
			else
			{
				var widgetArgs = new WidgetArgs
				{
					{ "onCancel", () => Game.RunAfterTick(() => Game.InitializeMod(mod, new Arguments())) },
					{ "content", content },
				};

				Ui.OpenWindow("CONTENT_PANEL", widgetArgs);
			}
		}

		static bool IsModInstalled(ModContent content)
		{
			return content.Packages
				.Where(p => p.Value.Required)
				.All(p => p.Value.TestFiles.All(f => File.Exists(Platform.ResolvePath(f))));
		}
	}

	public class ModContentInstallerLogic : ChromeLogic
	{
		[FluentReference]
		const string ManualInstall = "button-manual-install";

		[FluentReference]
		const string ImportWaiting = "modcontent-import-waiting";

		[FluentReference]
		const string ImportExtracting = "modcontent-import-extracting";

		[FluentReference]
		const string ImportDone = "modcontent-import-done";

		[FluentReference]
		const string ImportExtracted = "modcontent-import-extracted";

		[FluentReference]
		const string ImportCancelled = "modcontent-import-cancelled";

		[FluentReference]
		const string ImportFailed = "modcontent-import-failed";

		// The file picker belongs to the host UI shell, so the exchange goes through
		// request/result files in the support directory instead of a direct callback.
		const string ImportRequestFile = ".content-import.request";
		const string ImportResultFile = ".content-import.result";
		const string ImportStageFolder = ".content-import";
		const int ImportPollInterval = 600;
		const int ImportTimeoutPolls = 500;
		const int ImportStatusHold = 10000;

		static readonly string[] KnownMixes =
		[
			"allies.mix", "conquer.mix", "interior.mix", "lores.mix", "hires.mix", "local.mix",
			"russian.mix", "snow.mix", "sounds.mix", "speech.mix", "temperat.mix", "general.mix",
			"scores.mix", "cscores.mix", "movies.mix", "movies1.mix", "movies2.mix",
			"expand2.mix", "hires1.mix", "lores1.mix", "desert.mix"
		];

		readonly ModContent content;
		readonly ModData modData;
		readonly ScrollPanelWidget scrollPanel;
		readonly Widget template;
		readonly ButtonWidget importButton;
		readonly Func<string> defaultHeaderText;

		string statusMessage;
		int statusVersion;
		bool importBusy;
		int importPollCount;
		int importGeneration;

		readonly Dictionary<string, ModContent.ModSource> sources = [];
		readonly Dictionary<string, ModContent.ModDownload> downloads = [];

		bool sourceAvailable;

		[ObjectCreator.UseCtor]
		public ModContentInstallerLogic(ModData modData, Widget widget, ModContent content, Action onCancel)
		{
			this.content = content;
			this.modData = modData;

			var panel = widget.Get("CONTENT_PANEL");

			var sourceYaml = MiniYaml.Load(modData.DefaultFileSystem, content.Sources, null);
			foreach (var s in sourceYaml)
				sources.Add(s.Key, new ModContent.ModSource(s.Value));

			var downloadYaml = MiniYaml.Load(modData.DefaultFileSystem, content.Downloads, null);
			foreach (var d in downloadYaml)
				downloads.Add(d.Key, new ModContent.ModDownload(d.Value));

			scrollPanel = panel.Get<ScrollPanelWidget>("PACKAGES");
			template = scrollPanel.Get<ContainerWidget>("PACKAGE_TEMPLATE");
			var headerLabel = panel.Get<LabelWidget>("HEADER_LABEL");
			headerLabel.IncreaseHeightToFitCurrentText();
			var headerHeight = headerLabel.Bounds.Height;

			panel.Bounds.Height += headerHeight;
			panel.Bounds.Y -= headerHeight / 2;
			scrollPanel.Bounds.Y += headerHeight;

			var sourceButton = panel.Get<ButtonWidget>("CHECK_SOURCE_BUTTON");
			sourceButton.Bounds.Y += headerHeight;
			sourceButton.IsVisible = () => sourceAvailable;

			sourceButton.OnClick = () => Ui.OpenWindow("SOURCE_INSTALL_PANEL", new WidgetArgs
			{
				{ "sources", sources },
				{ "content", content },
			});

			var backButton = panel.Get<ButtonWidget>("BACK_BUTTON");
			backButton.Bounds.Y += headerHeight;
			backButton.OnClick = () => { CancelImport(); Ui.CloseWindow(); onCancel(); };

			// The header doubles as a status line while an import is in flight.
			defaultHeaderText = headerLabel.GetText;
			headerLabel.GetText = () => statusMessage ?? defaultHeaderText();

			importButton = panel.Get<ButtonWidget>("IMPORT_BUTTON");
			importButton.Bounds.Y += headerHeight;
			importButton.OnClick = BeginImport;

			PopulateContentList();
			Game.RunAfterTick(Ui.ResetTooltips);
		}

		public override void BecameVisible()
		{
			PopulateContentList();
		}

		void BeginImport()
		{
			if (importBusy)
				return;

			var generation = ++importGeneration;
			var supportDir = Platform.SupportDir;
			try
			{
				File.Delete(Path.Combine(supportDir, ImportResultFile));
				File.WriteAllText(Path.Combine(supportDir, ImportRequestFile), "import");
			}
			catch (Exception e)
			{
				Log.Write("install", $"Failed to request a content import: {e}");
				SetStatus(FluentProvider.GetMessage(ImportFailed, "message", SingleLine(e.Message)), ImportStatusHold);
				return;
			}

			importBusy = true;
			importButton.Disabled = true;
			importPollCount = 0;
			SetStatus(FluentProvider.GetMessage(ImportWaiting));
			Game.RunAfterTick(() => PollImportResult(generation));
		}

		void CancelImport()
		{
			if (!importBusy)
				return;

			importBusy = false;
			importButton.Disabled = false;
			importGeneration++;
			statusMessage = null;

			try
			{
				File.Delete(Path.Combine(Platform.SupportDir, ImportRequestFile));
			}
			catch (Exception e)
			{
				Log.Write("install", $"Failed to clean up the content import request: {e}");
			}
		}

		void PollImportResult(int generation)
		{
			if (!importBusy || generation != importGeneration)
				return;

			var resultPath = Path.Combine(Platform.SupportDir, ImportResultFile);
			string result = null;
			try
			{
				if (File.Exists(resultPath))
				{
					result = File.ReadAllText(resultPath);
					File.Delete(resultPath);
				}
			}
			catch (Exception e)
			{
				Log.Write("install", $"Failed to read the content import result: {e}");
				result = "ERR\n" + SingleLine(e.Message);
			}

			if (result == null)
			{
				if (++importPollCount > ImportTimeoutPolls)
				{
					EndImport();
					SetStatus(FluentProvider.GetMessage(ImportCancelled), ImportStatusHold);
					return;
				}

				Game.RunAfterDelay(ImportPollInterval, () => PollImportResult(generation));
				return;
			}

			ApplyImportResult(result, generation);
		}

		void ApplyImportResult(string result, int generation)
		{
			var lines = result.Replace("\r", string.Empty).Split('\n');
			var status = lines.Length > 0 ? lines[0].Trim() : string.Empty;
			var name = lines.Length > 1 ? lines[1].Trim().ToLowerInvariant() : string.Empty;

			if (status == "CANCEL")
			{
				EndImport();
				SetStatus(FluentProvider.GetMessage(ImportCancelled), ImportStatusHold);
				return;
			}

			if (status != "OK")
			{
				EndImport();
				SetStatus(FluentProvider.GetMessage(ImportFailed, "message", name.Length > 0 ? name : status), ImportStatusHold);
				return;
			}

			if (!IsSupportedImport(name))
			{
				EndImport();
				SetStatus(FluentProvider.GetMessage(ImportFailed, "message", name), ImportStatusHold);
				return;
			}

			var staged = Path.Combine(Platform.SupportDir, ImportStageFolder, name);
			if (!File.Exists(staged))
			{
				EndImport();
				SetStatus(FluentProvider.GetMessage(ImportFailed, "message", name), ImportStatusHold);
				return;
			}

			// Movie mixes have to be unpacked: the engine only plays loose .vqa files.
			if (IsMovieMix(name))
			{
				SetStatus(FluentProvider.GetMessage(ImportExtracting, "name", name));
				new Task(() =>
				{
					try
					{
						var count = ExtractMovieMix(modData, staged);
						File.Delete(staged);
						Game.RunAfterTick(() =>
						{
							if (generation != importGeneration)
								return;

							EndImport();
							RefreshContent();
							SetStatus(FluentProvider.GetMessage(ImportExtracted, "name", name, "count", count), ImportStatusHold);
						});
					}
					catch (Exception e)
					{
						Log.Write("install", $"Failed to extract {name}: {e}");
						Game.RunAfterTick(() =>
						{
							if (generation != importGeneration)
								return;

							EndImport();
							SetStatus(FluentProvider.GetMessage(ImportFailed, "message", SingleLine(e.Message)), ImportStatusHold);
						});
					}
				}).Start();

				return;
			}

			try
			{
				var target = ImportTargetPath(name);
				Directory.CreateDirectory(Path.GetDirectoryName(target));
				File.Move(staged, target, true);
			}
			catch (Exception e)
			{
				Log.Write("install", $"Failed to import {name}: {e}");
				EndImport();
				SetStatus(FluentProvider.GetMessage(ImportFailed, "message", SingleLine(e.Message)), ImportStatusHold);
				return;
			}

			EndImport();
			RefreshContent();
			SetStatus(FluentProvider.GetMessage(ImportDone, "name", name), ImportStatusHold);
		}

		void EndImport()
		{
			importBusy = false;
			importButton.Disabled = false;
			importGeneration++;
		}

		void RefreshContent()
		{
			PopulateContentList();
			Ui.ResetTooltips();
		}

		void SetStatus(string message, int holdMs = 0)
		{
			statusMessage = message;
			var version = ++statusVersion;
			if (holdMs > 0)
			{
				Game.RunAfterDelay(holdMs, () =>
				{
					if (statusVersion == version)
						statusMessage = null;
				});
			}
		}

		static bool IsSupportedImport(string name)
		{
			if (string.IsNullOrEmpty(name) || name.Contains('/') || name.Contains('\\') || name.Contains(".."))
				return false;

			if (name.EndsWith(".vqa") || name.EndsWith(".aud"))
				return true;

			return KnownMixes.Contains(name);
		}

		static bool IsMovieMix(string name)
		{
			return name == "movies.mix" || name == "movies1.mix" || name == "movies2.mix";
		}

		static string ImportTargetPath(string name)
		{
			var contentDir = Platform.ResolvePath("^SupportDir|Content/ra/v2");

			if (name.EndsWith(".vqa"))
				return Path.Combine(contentDir, "movies", name);

			if (name.EndsWith(".aud"))
				return Path.Combine(contentDir, "expand", name);

			if (name == "expand2.mix" || name == "hires1.mix" || name == "lores1.mix")
				return Path.Combine(contentDir, "expand", name);

			if (name == "desert.mix")
				return Path.Combine(contentDir, "cnc", name);

			return Path.Combine(contentDir, name);
		}

		static int ExtractMovieMix(ModData modData, string mixPath)
		{
			// The private file system finds the global mix database in the support
			// directory, which the mix loader needs to resolve the retail file names.
			var fs = new FS("ra", new Dictionary<string, Manifest>(), modData.PackageLoaders);
			fs.Mount("^SupportDir");

			var stream = File.OpenRead(mixPath);
			if (!fs.TryParsePackage(stream, Path.GetFileName(mixPath), out var package))
			{
				stream.Dispose();
				throw new InvalidDataException($"Unsupported mix file: {Path.GetFileName(mixPath)}");
			}

			using (package)
			{
				var moviesDir = Platform.ResolvePath("^SupportDir|Content/ra/v2/movies");
				Directory.CreateDirectory(moviesDir);

				var count = 0;
				foreach (var entry in package.Contents.ToArray())
				{
					if (!entry.EndsWith(".vqa", StringComparison.OrdinalIgnoreCase))
						continue;

					using (var source = package.GetStream(entry))
					{
						if (source == null)
							continue;

						using (var target = File.Create(Path.Combine(moviesDir, entry.ToLowerInvariant())))
							source.CopyTo(target);

						count++;
					}
				}

				return count;
			}
		}

		static string SingleLine(string message)
		{
			var line = message.Replace('\r', ' ').Replace('\n', ' ');
			return line.Length > 80 ? line[..80] : line;
		}

		void PopulateContentList()
		{
			scrollPanel.RemoveChildren();

			foreach (var p in content.Packages)
			{
				var container = template.Clone();
				var titleWidget = container.Get<LabelWidget>("TITLE");
				var title = FluentProvider.GetMessage(p.Value.Title);
				titleWidget.GetText = () => title;

				var requiredWidget = container.Get<LabelWidget>("REQUIRED");
				requiredWidget.IsVisible = () => p.Value.Required;

				var sourceWidget = container.Get<ImageWidget>("SOURCE");
				var sourceList = p.Value.Sources.Select(s => sources[s].Title).Distinct().JoinWith("\n");
				var isSourceAvailable = sourceList.Length != 0;
				sourceWidget.GetTooltipText = () => sourceList;
				sourceWidget.IsVisible = () => isSourceAvailable;

				var installed = p.Value.IsInstalled();
				var downloadButton = container.Get<ButtonWidget>("DOWNLOAD");
				var downloadEnabled = !installed && p.Value.Download != null;
				downloadButton.IsVisible = () => downloadEnabled;

				if (downloadEnabled)
				{
					var widgetArgs = new WidgetArgs
					{
						{ "download", downloads[p.Value.Download] },
						{ "onSuccess", () => { } }
					};

					downloadButton.OnClick = () => Ui.OpenWindow("PACKAGE_DOWNLOAD_PANEL", widgetArgs);
				}

				var installedWidget = container.Get<LabelWidget>("INSTALLED");
				installedWidget.IsVisible = () => installed;

				var requiresSourceWidget = container.Get<LabelWidget>("REQUIRES_SOURCE");
				requiresSourceWidget.IsVisible = () => !installed && !downloadEnabled;
				if (!isSourceAvailable)
				{
					var manualInstall = FluentProvider.GetMessage(ManualInstall);
					requiresSourceWidget.GetText = () => manualInstall;
				}

				scrollPanel.AddChild(container);
			}

			sourceAvailable = content.Packages.Select(kvp => kvp.Value).Any(p => p.Sources.Length > 0 && !p.IsInstalled());
		}
	}
}
