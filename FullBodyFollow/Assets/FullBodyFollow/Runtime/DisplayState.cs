using System;
using UnityEngine;

namespace FullBodyFollow
{
    /// <summary>The independently switchable kinds of display element on each side.</summary>
    public enum DisplayElement { Vertex, Edge, Midpoint, Midline }
    [Serializable] public sealed class SideState
    {
        public bool enabled = true;
        public bool[] vertices = { true,true,true,true,true };
        public bool[] edges = new bool[10];
        // One marker per edge, placed at that edge's midpoint; switched independently of the edge itself.
        public bool[] midpoints = new bool[10];
        // Segments joining the midpoints of neighbouring perimeter edges (the inner pentagon).
        public bool[] midlines = new bool[5];
        public bool[] Elements(DisplayElement element)
        {
            switch (element)
            {
                case DisplayElement.Vertex: return vertices;
                case DisplayElement.Edge: return edges;
                case DisplayElement.Midpoint: return midpoints;
                case DisplayElement.Midline: return midlines;
                default: throw new ArgumentOutOfRangeException(nameof(element));
            }
        }
    }
    [Serializable] public sealed class DisplayState
    {
        public const int VertexCount = 5, EdgeCount = 10, MidlineCount = 5, ElementsPerSide = VertexCount + 2 * EdgeCount + MidlineCount;
        public const int PresetCount = 9;
        public SideState self = new SideState(), other = new SideState();
        public bool linked;
        public int revision;
        // Lexicographic pairs: H-LH,H-RH,H-LF,H-RF,LH-RH,LH-LF,LH-RF,RH-LF,RH-RF,LF-RF.
        public static readonly string[] VertexNames = { "Head","Left hand","Right hand","Left foot","Right foot" };
        // Perimeter edges in walking order: head–right hand, right hand–right foot, right foot–left foot, left foot–left hand, left hand–head.
        public static readonly int[] Perimeter = { 1, 8, 9, 5, 0 };
        // 0–3: original presets. 4–8: stereo-robustness pilot presets (docs/stereo_robustness_pilot_spec.md).
        public static readonly string[] PresetNames = { "Points","Outline","All edges","None",
            "Pilot: points","Pilot: lines","Pilot: lines + midpoints","Pilot: points + lines","Pilot: points + lines + midpoints" };
        public static int Count(DisplayElement element) =>
            element == DisplayElement.Vertex ? VertexCount : element == DisplayElement.Midline ? MidlineCount : EdgeCount;
        public static (int a,int b) Edge(int index)
        {
            int e = 0;
            for (int a = 0; a < 5; a++) for (int b = a+1; b < 5; b++) if (e++ == index) return (a,b);
            throw new ArgumentOutOfRangeException(nameof(index));
        }
        public static string EdgeName(int index)
        {
            var pair = Edge(index); return VertexNames[pair.a] + " — " + VertexNames[pair.b];
        }
        /// <summary>Midpoint of edge <paramref name="index"/> for the five displayed vertex positions.</summary>
        public static Vector3 Midpoint(Vector3[] vertices,int index)
        {
            var pair = Edge(index); return (vertices[pair.a] + vertices[pair.b]) * .5f;
        }
        /// <summary>The two perimeter edges whose midpoints midline <paramref name="index"/> joins.</summary>
        public static (int edgeA,int edgeB) Midline(int index)
        {
            if (index < 0 || index >= MidlineCount) throw new ArgumentOutOfRangeException(nameof(index));
            return (Perimeter[index], Perimeter[(index + 1) % MidlineCount]);
        }
        public static (Vector3 a,Vector3 b) MidlineEnds(Vector3[] vertices,int index)
        {
            var pair = Midline(index); return (Midpoint(vertices,pair.edgeA), Midpoint(vertices,pair.edgeB));
        }
        public SideState Side(bool isOther) => isOther ? other : self;
        public bool Visible(bool isOther, DisplayElement element, int index)
        {
            var s = Side(isOther); return s.enabled && s.Elements(element)[index];
        }
        public void Set(bool isOther, DisplayElement element, int index, bool enabled)
        {
            Side(isOther).Elements(element)[index] = enabled;
            if (linked) Side(!isOther).Elements(element)[index] = enabled;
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
        /// <summary>Applies a built-in preset to one side (and to the other side too while linked).</summary>
        public void Preset(int preset, bool isOther)
        {
            if (preset < 0 || preset >= PresetCount) throw new ArgumentOutOfRangeException(nameof(preset));
            // Pilot presets use the perimeter only; "+ midpoints" adds the five perimeter midpoint markers together with the inner pentagon.
            bool vertices = preset == 0 || preset == 1 || preset == 2 || preset == 4 || preset == 7 || preset == 8;
            bool perimeter = preset == 1 || preset == 5 || preset == 6 || preset == 7 || preset == 8;
            bool allEdges = preset == 2, pilotMidpoints = preset == 6 || preset == 8;
            var s = Side(isOther);
            for (int i = 0; i < VertexCount; i++) s.vertices[i] = vertices;
            for (int i = 0; i < EdgeCount; i++)
            {
                bool onPerimeter = Array.IndexOf(Perimeter, i) >= 0;
                s.edges[i] = allEdges || (perimeter && onPerimeter);
                s.midpoints[i] = pilotMidpoints && onPerimeter;
            }
            for (int i = 0; i < MidlineCount; i++) s.midlines[i] = pilotMidpoints;
            if (linked) { if (isOther) self = JsonCopy.Of(other); else other = JsonCopy.Of(self); }
            revision++;
        }
    }
    [Serializable] public sealed class DisplayPreset { public string name; public DisplayState state; public Appearance appearance; }
    [Serializable] public sealed class PresetCollection { public DisplayPreset[] presets = Array.Empty<DisplayPreset>(); }
}
