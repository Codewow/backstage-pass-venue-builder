using System;
using System.Collections.Generic;
using System.Linq;
using BackstagePass.Charts;
using BackstagePass.Library;
using BackstagePass.VenueBuilder.Model;

namespace BackstagePass.VenueBuilder.Game;

/// <summary>Sections and beat grid of a Clone Hero song, read from its notes.mid / notes.chart with the loader's parsers.</summary>
internal sealed class SongChartInfo
{
    public List<(long TimeMs, string Name)> Sections = new();
    public List<long> Beats = new();
    public List<long> Measures = new();
    public string Error;

    /// <summary>Pure managed work: safe to run on a worker thread.</summary>
    public static SongChartInfo Read(CustomSong song, long lengthMs)
    {
        var info = new SongChartInfo();
        try
        {
            var m = song.IsMidi ? MidiReader.Read(song.ChartPath) : ChartFileReader.Read(song.ChartPath);
            m.BuildTempoMap();
            foreach (var (tick, name) in m.Sections.OrderBy(s => s.Tick))
                info.Sections.Add((m.TickToUs(tick) / 1000, name));
            long end = Math.Max(lengthMs, m.TickToUs(m.LastTick) / 1000 + 1);
            info.Beats = QuickFill.BeatsFromTempoMap(m.Tempos, m.Resolution, end);

            // measure lines from time signatures (numerator beats of 4/denominator)
            var ts = m.TimeSigs.OrderBy(t => t.Tick).ToList();
            int si = 0;
            for (long tick = 0; ;)
            {
                while (si + 1 < ts.Count && ts[si + 1].Tick <= tick) si++;
                long us = m.TickToUs(tick);
                if (us / 1000 >= end || info.Measures.Count > 20000) break;
                info.Measures.Add(us / 1000);
                int num = ts.Count > 0 ? Math.Max(1, ts[si].Num) : 4;
                int denExp = ts.Count > 0 ? ts[si].DenExp : 2;
                long measureTicks = Math.Max(1, (long)(m.Resolution * num * 4 / Math.Pow(2, denExp)));
                tick += measureTicks;
            }
        }
        catch (Exception e)
        {
            info.Error = e.Message;
            info.Beats = QuickFill.FixedBeats(120, Math.Max(lengthMs, 1));
        }
        return info;
    }
}
