using System;
using UnityEngine;

namespace FullBodyFollow
{
    [Serializable] public sealed class SideState
    {
        public bool enabled = true;
        public bool[] vertices = { true,true,true,true,true };
        public bool[] edges = new bool[10];
    }
    [Serializable] public sealed class DisplayState
    {
        public SideState self = new SideState(), other = new SideState();
        public bool linked;
        public int revision;
        // Lexicographic pairs: H-LH,H-RH,H-LF,H-RF,LH-RH,LH-LF,LH-RF,RH-LF,RH-RF,LF-RF.
        public static readonly string[] VertexNames = { "Head","Left hand","Right hand","Left foot","Right foot" };
        public static (int a,int b) Edge(int index)
        {
            int e = 0;
            for (int a = 0; a < 5; a++) for (int b = a+1; b < 5; b++) if (e++ == index) return (a,b);
            throw new ArgumentOutOfRangeException(nameof(index));
        }
        public SideState Side(bool isOther) => isOther ? other : self;
        public bool Visible(bool isOther, bool edge, int index)
        {
            var s = Side(isOther); return s.enabled && (edge ? s.edges[index] : s.vertices[index]);
        }
        public void Set(bool isOther, bool edge, int index, bool enabled)
        {
            var s = Side(isOther); (edge ? s.edges : s.vertices)[index] = enabled;
            if (linked) { s = Side(!isOther); (edge ? s.edges : s.vertices)[index] = enabled; }
            revision++;
        }
        public void SetSide(bool isOther, bool enabled)
        {
            Side(isOther).enabled = enabled; if (linked) Side(!isOther).enabled = enabled; revision++;
        }
        public void Link(bool enabled, bool fromOther = false)
        {
            linked = enabled;
            if (enabled) { if (fromOther) self = JsonCopy.Of(other); else other = JsonCopy.Of(self); }
            revision++;
        }
        public void Preset(int preset, bool isOther)
        {
            if (preset < 0 || preset > 3) throw new ArgumentOutOfRangeException(nameof(preset));
            var s = Side(isOther);
            for (int i = 0; i < 5; i++) s.vertices[i] = preset != 3;
            for (int i = 0; i < 10; i++) s.edges[i] = preset == 2 || (preset == 1 && (i == 0 || i == 1 || i == 5 || i == 8 || i == 9));
            if (linked) { if (isOther) self = JsonCopy.Of(other); else other = JsonCopy.Of(self); }
            revision++;
        }
    }
    [Serializable] public sealed class DisplayPreset { public string name; public DisplayState state; public Appearance appearance; }
    [Serializable] public sealed class PresetCollection { public DisplayPreset[] presets = Array.Empty<DisplayPreset>(); }
}
