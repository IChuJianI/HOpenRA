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
using System.Diagnostics;
using System.Linq;
using OpenRA.Graphics;
using OpenRA.Support;
using OpenRA.Widgets;

namespace OpenRA.Mods.Common.Widgets.Logic
{
	public class PerfDebugLogic : ChromeLogic
	{
		[FluentReference]
		const string FpsKey = "perf-readout-fps";

		[FluentReference]
		const string TickKey = "perf-readout-tick";

		[FluentReference]
		const string RenderKey = "perf-readout-render";

		[FluentReference]
		const string SimKey = "perf-readout-sim";

		[FluentReference]
		const string UnitsKey = "perf-readout-units";

		[FluentReference]
		const string CpuKey = "perf-readout-cpu";

		const double SampleWindowMs = 1000;
		const double TextUpdateMs = 250;
		const double CpuSampleWindowMs = 1500;

		readonly WorldRenderer worldRenderer;
		readonly Stopwatch clock = Stopwatch.StartNew();
		readonly List<(int Tick, int Frame, double Time)> frameSamples = new(256);
		readonly List<(double Time, long Process, long Thread)> cpuSamples = new(16);

		string cachedText = string.Empty;
		double lastUpdateTime = double.NegativeInfinity;
		bool cpuUnavailable;

		[ObjectCreator.UseCtor]
		public PerfDebugLogic(Widget widget, WorldRenderer worldRenderer)
		{
			this.worldRenderer = worldRenderer;

			var perfGraph = widget.Get("GRAPH_BG");
			perfGraph.IsVisible = () => Game.Settings.Debug.PerfGraph;

			var perfText = widget.Get<LabelWidget>("PERF_TEXT");
			perfText.IsVisible = () => Game.Settings.Debug.PerfText;
			perfText.GetText = UpdateText;

			Game.AfterGameStart += ResetSamples;
		}

		void ResetSamples()
		{
			frameSamples.Clear();
			cpuSamples.Clear();
			lastUpdateTime = double.NegativeInfinity;
		}

		string UpdateText()
		{
			var now = clock.Elapsed.TotalMilliseconds;
			frameSamples.Add((Game.LocalTick, Game.RenderFrame, now));

			// Drop samples older than the averaging window.
			var first = frameSamples.FindIndex(s => s.Time >= now - SampleWindowMs);
			if (first > 0)
				frameSamples.RemoveRange(0, first);

			if (now - lastUpdateTime < TextUpdateMs)
				return cachedText;

			lastUpdateTime = now;

			var (fps, frameMs, tps) = Rates();
			var lines = new List<string>(6)
			{
				FluentProvider.GetMessage(FpsKey,
					"fps", fps.ToString("0"),
					"frame", frameMs.ToString("0.0"))
			};

			var world = worldRenderer?.World;
			if (world != null)
			{
				var samples = Math.Max(1, Game.Settings.Debug.Samples);
				lines.Add(FluentProvider.GetMessage(TickKey,
					"tick", Average("tick_time", samples),
					"actors", Average("tick_actors", samples)));
				lines.Add(FluentProvider.GetMessage(RenderKey,
					"render", Average("render", samples),
					"world", Average("render_world", samples),
					"ui", Average("render_widgets", samples),
					"flip", Average("render_flip", samples)));
				lines.Add(FluentProvider.GetMessage(SimKey, "tps", tps.ToString("0")));
				lines.Add(FluentProvider.GetMessage(UnitsKey, "units", world.Actors.Count().ToString()));
			}

			lines.Add(CpuLine(now));
			cachedText = string.Join("\n", lines);
			return cachedText;
		}

		(double Fps, double FrameMs, double Tps) Rates()
		{
			if (frameSamples.Count < 2)
				return (0, 0, 0);

			var oldest = frameSamples[0];
			var newest = frameSamples[^1];
			var seconds = (newest.Time - oldest.Time) / 1000;
			if (seconds <= 0.01)
				return (0, 0, 0);

			var fps = Math.Max(0, (newest.Frame - oldest.Frame) / seconds);
			var tps = Math.Max(0, (newest.Tick - oldest.Tick) / seconds);
			return (fps, fps > 0 ? 1000 / fps : 0, tps);
		}

		static string Average(string item, int samples)
		{
			return PerfHistory.Items[item].Average(samples).ToString("0.0");
		}

		string CpuLine(double now)
		{
			if (!cpuUnavailable && OhosPerf.TryGetCpuTime(out var processNs, out var threadNs))
			{
				cpuSamples.Add((now, processNs, threadNs));
				while (cpuSamples.Count > 2 && now - cpuSamples[0].Time > CpuSampleWindowMs)
					cpuSamples.RemoveAt(0);

				if (cpuSamples.Count >= 2)
				{
					var oldest = cpuSamples[0];
					var elapsed = now - oldest.Time;
					if (elapsed >= TextUpdateMs)
					{
						var main = Math.Max(0, (threadNs - oldest.Thread) / 1e6 / elapsed * 100);
						var total = Math.Max(0, (processNs - oldest.Process) / 1e6 / elapsed * 100);
						var other = Math.Max(0, total - main);

						return FluentProvider.GetMessage(CpuKey,
							"main", main.ToString("0"),
							"other", other.ToString("0"),
							"total", total.ToString("0"));
					}
				}
			}
			else if (!cpuUnavailable)
				cpuUnavailable = true;

			return FluentProvider.GetMessage(CpuKey, "main", "—", "other", "—", "total", "—");
		}

		bool disposed;
		protected override void Dispose(bool disposing)
		{
			if (disposing && !disposed)
			{
				disposed = true;
				Game.AfterGameStart -= ResetSamples;
			}

			base.Dispose(disposing);
		}
	}
}