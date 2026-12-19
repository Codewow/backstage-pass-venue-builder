using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime;
using BackstagePass.VenueBuilder.Model;
using GChart = RebirthCommon.Parsing.Chart;

namespace BackstagePass.VenueBuilder.Game;

/// <summary>
/// Reads the venue show / sections that the game currently has loaded for the song (whatever the loader put into
/// Chart.Venue - converted VENUE track, auto-generated, or an earlier backstage_venue.json), via raw IL2CPP memory:
///   ManagedList&lt;T&gt;: object +0x10 = T[] buffer, +0x1C = Count; array length at +0x18, elements at +0x20.
///   (Microseconds, string[]) / (Microseconds, NonNullString): 16-byte elements, reference at +8.
///   NativeList&lt;(Microseconds, Mood:int / flags:byte)&gt;: 16-byte elements, value at +8.
/// </summary>
internal static unsafe class GameChartReader
{
    public static VenueDoc ImportVenue(GChart chart, List<string> notes)
    {
        var doc = new VenueDoc();
        var v = chart.Venue;
        if (v == null) { notes.Add("chart has no venue track"); return doc; }
        StringEvents(v.Lighting.Pointer, doc[Lane.Lighting]);
        StringEvents(v.CameraCuts.Pointer, doc[Lane.Camera]);
        StringEvents(v.VenueTriggers.Pointer, doc[Lane.Trigger]);
        try
        {
            var m = v.Moods;
            byte* p = (byte*)m.Data;
            for (int i = 0; i < m.Count; i++)
            {
                long us = *(long*)(p + i * 16);
                int mood = *(int*)(p + i * 16 + 8);
                if (mood >= 0 && mood < VenueDoc.Moods.Length) doc[Lane.Mood].Add(new VenueEvent(us / 1000, VenueDoc.Moods[mood]));
            }
        }
        catch (Exception e) { notes.Add("moods: " + e.Message); }
        try { Flags(v.Spotlights.Data, v.Spotlights.Count, doc[Lane.Spotlight], VenueDoc.Locations, null); } catch (Exception e) { notes.Add("spotlights: " + e.Message); }
        try { Flags(v.SingAlongs.Data, v.SingAlongs.Count, doc[Lane.SingAlong], VenueDoc.Locations, null); } catch (Exception e) { notes.Add("sing-alongs: " + e.Message); }
        try { Flags(v.PerformerPriorities.Data, v.PerformerPriorities.Count, doc[Lane.Focus], VenueDoc.Performers, "All"); } catch (Exception e) { notes.Add("priorities: " + e.Message); }
        try { Flags(v.PerformerAvoidances.Data, v.PerformerAvoidances.Count, doc[Lane.Avoid], VenueDoc.Performers, "All"); } catch (Exception e) { notes.Add("avoidances: " + e.Message); }
        doc[Lane.Lighting].RemoveAll(e => e.Values.Count == 0);
        doc.SortAll();
        return doc;
    }

    /// <summary>Chart.Sections ((Microseconds, NonNullString)), used when the song files have no section events.</summary>
    public static List<(long TimeMs, string Name)> Sections(GChart chart)
    {
        var list = new List<(long, string)>();
        try
        {
            IntPtr ml = chart.Sections.Pointer;
            ForEach(ml, (us, refPtr) =>
            {
                if (refPtr != IntPtr.Zero) list.Add((us / 1000, IL2CPP.Il2CppStringToManaged(refPtr)));
            });
        }
        catch (Exception e) { Plugin.L.LogWarning("Chart.Sections: " + e.Message); }
        return list;
    }

    static void ForEach(IntPtr list, Action<long, IntPtr> each)
    {
        if (list == IntPtr.Zero) return;
        IntPtr buffer = *(IntPtr*)((byte*)list + 0x10);
        int count = *(int*)((byte*)list + 0x1C);
        if (buffer == IntPtr.Zero || count <= 0) return;
        long max = *(long*)((byte*)buffer + 0x18);
        count = (int)Math.Min(count, max);
        byte* elems = (byte*)buffer + 0x20;
        for (int i = 0; i < count; i++) each(*(long*)(elems + i * 16), *(IntPtr*)(elems + i * 16 + 8));
    }

    static void StringEvents(IntPtr list, List<VenueEvent> into)
    {
        ForEach(list, (us, arr) =>
        {
            var ev = new VenueEvent { TimeMs = us / 1000 };
            if (arr != IntPtr.Zero)
            {
                long n = *(long*)((byte*)arr + 0x18);
                for (int j = 0; j < n && j < 64; j++)
                {
                    IntPtr s = *(IntPtr*)((byte*)arr + 0x20 + j * 8);
                    if (s != IntPtr.Zero) ev.Values.Add(IL2CPP.Il2CppStringToManaged(s));
                }
            }
            into.Add(ev);
        });
    }

    static void Flags(void* data, int count, List<VenueEvent> into, string[] names, string allName)
    {
        byte* p = (byte*)data;
        if (p == null) return;
        for (int i = 0; i < count; i++)
        {
            long us = *(long*)(p + i * 16);
            int f = p[i * 16 + 8];
            var vals = new List<string>();
            if (allName != null && (f & 15) == 15) vals.Add(allName);
            else
                for (int b = 0; b < 4; b++) if ((f & (1 << b)) != 0) vals.Add(names[b]);
            into.Add(new VenueEvent { TimeMs = us / 1000, Values = vals });
        }
    }
}
