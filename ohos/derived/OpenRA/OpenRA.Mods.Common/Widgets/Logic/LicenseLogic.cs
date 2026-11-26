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
using OpenRA.Widgets;

namespace OpenRA.Mods.Common.Widgets.Logic
{
	public class LicenseLogic : ChromeLogic
	{
		[FluentReference]
		const string NotAvailable = "label-not-available";

		[FluentReference]
		const string ProjectsLocal = "license-projects-local";

		[FluentReference]
		const string ProjectsUpstream = "license-projects-upstream";

		[FluentReference]
		const string ProjectsNote = "license-projects-note";

		enum LicenseTab { Notices, Gpl, Projects }

		// Labels draw all of their text every frame, so split long licence files
		// into chunks and let the scroll panel cull the off-screen ones.
		const int LinesPerChunk = 120;

		readonly ScrollPanelWidget scrollPanel;
		readonly LabelWidget template;

		readonly bool showNoticesTab;
		readonly bool showGplTab;
		LicenseTab currentTab;
		readonly string notices;
		readonly string gpl;

		[ObjectCreator.UseCtor]
		public LicenseLogic(Widget widget, ModData modData, Action onExit)
		{
			var panel = widget.Get("LICENSE_PANEL");

			panel.Get<ButtonWidget>("BACK_BUTTON").OnClick = () =>
			{
				Ui.CloseWindow();
				onExit();
			};

			var tabContainer = panel.Get("TAB_CONTAINER");

			notices = ReadEngineFile("THIRD_PARTY_NOTICES.txt");
			var licenseTexts = ReadEngineFile("THIRD_PARTY_LICENSES.txt");
			if (!string.IsNullOrEmpty(licenseTexts))
			{
				var separator = "\n\n" + new string('=', 78) + "\nFull License Texts / 完整许可证文本\n" + new string('=', 78) + "\n\n";
				notices = string.IsNullOrEmpty(notices) ? licenseTexts : notices + separator + licenseTexts;
			}

			showNoticesTab = !string.IsNullOrEmpty(notices);
			var noticesTab = tabContainer.Get<ButtonWidget>("NOTICES_TAB");
			noticesTab.IsVisible = () => showNoticesTab;
			noticesTab.IsHighlighted = () => currentTab == LicenseTab.Notices;
			noticesTab.OnClick = () => ShowText(LicenseTab.Notices);

			gpl = ReadEngineFile("COPYING");
			showGplTab = !string.IsNullOrEmpty(gpl);
			var gplTab = tabContainer.Get<ButtonWidget>("GPL_TAB");
			gplTab.IsVisible = () => showGplTab;
			gplTab.IsHighlighted = () => currentTab == LicenseTab.Gpl;
			gplTab.OnClick = () => ShowText(LicenseTab.Gpl);

			var projectsTab = tabContainer.Get<ButtonWidget>("PROJECTS_TAB");
			projectsTab.IsHighlighted = () => currentTab == LicenseTab.Projects;
			projectsTab.OnClick = () => ShowText(LicenseTab.Projects);

			scrollPanel = panel.Get<ScrollPanelWidget>("LICENSE_DISPLAY");
			template = scrollPanel.Get<LabelWidget>("LICENSE_TEMPLATE");

			tabContainer.IsVisible = () => true;
			scrollPanel.Bounds.Y += tabContainer.Bounds.Height;
			scrollPanel.Bounds.Height -= tabContainer.Bounds.Height;

			if (showNoticesTab)
				ShowText(LicenseTab.Notices);
			else if (showGplTab)
				ShowText(LicenseTab.Gpl);
			else
				ShowText(LicenseTab.Projects);
		}

		static string ProjectsText()
		{
			var lines = new[]
			{
				FluentProvider.GetMessage(ProjectsLocal),
				"https://github.com/IChuJianI/HOpenRA",
				"",
				FluentProvider.GetMessage(ProjectsUpstream),
				"https://github.com/OpenRA/OpenRA",
				"",
				FluentProvider.GetMessage(ProjectsNote),
			};

			return string.Join("\n", lines);
		}

		void ShowText(LicenseTab tab)
		{
			currentTab = tab;

			scrollPanel.RemoveChildren();
			var text = tab switch
			{
				LicenseTab.Notices => notices,
				LicenseTab.Gpl => gpl,
				_ => ProjectsText(),
			};

			if (string.IsNullOrEmpty(text))
				text = FluentProvider.GetMessage(NotAvailable);

			foreach (var chunk in Chunk(text, LinesPerChunk))
			{
				var label = template.Clone();
				var lines = chunk;
				label.GetText = () => lines;
				label.IncreaseHeightToFitCurrentText();
				scrollPanel.AddChild(label);
			}
		}

		static IEnumerable<string> Chunk(string text, int linesPerChunk)
		{
			var lines = text.Split('\n');
			for (var i = 0; i < lines.Length; i += linesPerChunk)
				yield return string.Join("\n", lines, i, Math.Min(linesPerChunk, lines.Length - i));
		}

		static string ReadEngineFile(string name)
		{
			var path = Platform.ResolvePath("^EngineDir|" + name);
			if (!File.Exists(path))
			{
				Console.WriteLine($"license: '{path}' not found; tab hidden");
				return null;
			}

			return File.ReadAllText(path).Replace("\r\n", "\n").Replace('\t', ' ');
		}
	}
}