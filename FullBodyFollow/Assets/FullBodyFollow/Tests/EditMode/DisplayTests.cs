using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEngine;

namespace FullBodyFollow.Tests
{
    /// <summary>Display elements including the per-edge midpoint markers: state, presets, logging and the scene objects.</summary>
    public class DisplayTests
    {
        private string directory;
        [SetUp] public void SetUp(){directory=Path.Combine(Path.GetTempPath(),"fullbody-display-"+Guid.NewGuid().ToString("N"));}
        [TearDown] public void TearDown(){if(Directory.Exists(directory))Directory.Delete(directory,true);}

        private static readonly DisplayElement[] Elements={DisplayElement.Vertex,DisplayElement.Edge,DisplayElement.Midpoint,DisplayElement.Midline};
        private static List<(bool side,DisplayElement element,int index)> AllElements()
        {
            var all=new List<(bool,DisplayElement,int)>();
            foreach(bool side in new[]{false,true})foreach(var element in Elements)for(int i=0;i<DisplayState.Count(element);i++)all.Add((side,element,i));
            return all;
        }
        [Test] public void EachOfTheSixtyElementsSwitchesAloneWhenSidesAreNotLinked()
        {
            var all=AllElements();Assert.AreEqual(2*DisplayState.ElementsPerSide,all.Count);Assert.AreEqual(60,all.Count);
            foreach(var target in all)
            {
                // Start from everything off, switch exactly one element on, and require that only it is visible.
                var s=new DisplayState();foreach(var x in all)s.Set(x.side,x.element,x.index,false);
                s.Set(target.side,target.element,target.index,true);
                foreach(var x in all)Assert.AreEqual(x.Equals(target),s.Visible(x.side,x.element,x.index),target+" vs "+x);
                // And the reverse: everything on, exactly one off.
                foreach(var x in all)s.Set(x.side,x.element,x.index,true);
                s.Set(target.side,target.element,target.index,false);
                foreach(var x in all)Assert.AreEqual(!x.Equals(target),s.Visible(x.side,x.element,x.index),target+" vs "+x);
            }
        }
        [Test] public void MidpointIsIndependentOfItsEdgeAndEndVertices()
        {
            for(int i=0;i<10;i++)
            {
                var pair=DisplayState.Edge(i);var s=new DisplayState();
                // Midpoint only: the edge and both end spheres are off.
                s.Set(true,DisplayElement.Midpoint,i,true);s.Set(true,DisplayElement.Edge,i,false);
                s.Set(true,DisplayElement.Vertex,pair.a,false);s.Set(true,DisplayElement.Vertex,pair.b,false);
                Assert.IsTrue(s.Visible(true,DisplayElement.Midpoint,i));Assert.IsFalse(s.Visible(true,DisplayElement.Edge,i));
                // Edge only: the midpoint is off.
                s.Set(true,DisplayElement.Edge,i,true);s.Set(true,DisplayElement.Midpoint,i,false);
                Assert.IsTrue(s.Visible(true,DisplayElement.Edge,i));Assert.IsFalse(s.Visible(true,DisplayElement.Midpoint,i));
            }
        }
        [Test] public void LinkMirrorsMidpointsInBothDirectionsAndSideSwitchHidesThem()
        {
            var s=new DisplayState();s.Set(true,DisplayElement.Midpoint,3,true);
            Assert.IsFalse(s.Visible(false,DisplayElement.Midpoint,3),"Unlinked sides stay separate.");
            s.Link(true,fromOther:true);Assert.IsTrue(s.Visible(false,DisplayElement.Midpoint,3),"Linking from the partner side copies its midpoints.");
            s.Set(false,DisplayElement.Midpoint,7,true);Assert.IsTrue(s.Visible(true,DisplayElement.Midpoint,7));
            s.Set(true,DisplayElement.Midpoint,3,false);Assert.IsFalse(s.Visible(false,DisplayElement.Midpoint,3));
            s.Link(false);s.Set(false,DisplayElement.Midpoint,7,false);Assert.IsTrue(s.Visible(true,DisplayElement.Midpoint,7),"Unlinking stops mirroring.");
            s.SetSide(true,false);Assert.IsFalse(s.Visible(true,DisplayElement.Midpoint,7));Assert.IsTrue(s.other.midpoints[7],"The side switch hides without erasing the element state.");
        }
        [Test] public void EveryElementChangeAdvancesTheDisplayStateNumber()
        {
            var s=new DisplayState();int revision=s.revision;
            foreach(var x in AllElements()){s.Set(x.side,x.element,x.index,true);Assert.AreEqual(++revision,s.revision);}
        }
        [Test] public void MidpointLiesHalfwayBetweenTheEdgeEndpoints()
        {
            var v=new[]{new Vector3(0,1.6f,0),new Vector3(-.7f,1.2f,.3f),new Vector3(.8f,1.1f,.4f),new Vector3(-.2f,.1f,0),new Vector3(.25f,.08f,.1f)};
            for(int i=0;i<10;i++)
            {
                var pair=DisplayState.Edge(i);var m=DisplayState.Midpoint(v,i);
                Assert.Less(Vector3.Distance(m,(v[pair.a]+v[pair.b])/2),1e-6f);
                Assert.That(Vector3.Distance(m,v[pair.a]),Is.EqualTo(Vector3.Distance(m,v[pair.b])).Within(1e-6));
            }
        }
        [Test] public void StateAndPresetJsonKeepMidpointsAndOlderJsonLoadsWithNone()
        {
            var state=new DisplayState();state.Set(false,DisplayElement.Midpoint,4,true);state.Set(true,DisplayElement.Midpoint,9,true);state.Set(true,DisplayElement.Midline,2,true);
            var appearance=new Appearance{midpointDiameter=.02f,selfMidpointColor=Color.red,otherMidpointColor=Color.green};
            var collection=new PresetCollection{presets=new[]{new DisplayPreset{name="pilot",state=state,appearance=appearance}}};
            var back=JsonUtility.FromJson<PresetCollection>(JsonUtility.ToJson(collection)).presets[0];
            CollectionAssert.AreEqual(state.self.midpoints,back.state.self.midpoints);CollectionAssert.AreEqual(state.other.midpoints,back.state.other.midpoints);CollectionAssert.AreEqual(state.other.midlines,back.state.other.midlines);Assert.IsTrue(back.state.other.midlines[2]);
            Assert.AreEqual(.02f,back.appearance.midpointDiameter);Assert.AreEqual(Color.red,back.appearance.selfMidpointColor);Assert.AreEqual(Color.green,back.appearance.otherMidpointColor);
            // JSON written before midpoints existed has no such field; it must load as "no midpoints" and still validate.
            const string old="{\"self\":{\"enabled\":true,\"vertices\":[true,true,true,true,true],\"edges\":[true,false,false,false,false,false,false,false,false,false]},\"other\":{\"enabled\":true,\"vertices\":[true,true,true,true,true],\"edges\":[false,false,false,false,false,false,false,false,false,false]},\"linked\":false,\"revision\":3}";
            var loaded=JsonUtility.FromJson<DisplayState>(old);Assert.AreEqual(10,loaded.self.midpoints.Length);CollectionAssert.DoesNotContain(loaded.self.midpoints,true);Assert.AreEqual(5,loaded.other.midlines.Length);CollectionAssert.DoesNotContain(loaded.other.midlines,true);
            Assert.IsTrue(loaded.self.edges[0]);Assert.DoesNotThrow(()=>new AppConfig{display=loaded}.ValidateSettings());
        }
        [Test] public void PerimeterWalksHeadRightHandRightFootLeftFootLeftHandAndMidlinesJoinNeighbours()
        {
            // head=0, left hand=1, right hand=2, left foot=3, right foot=4.
            var expected=new[]{(0,2),(2,4),(3,4),(1,3),(0,1)};
            for(int k=0;k<5;k++)Assert.AreEqual(expected[k],DisplayState.Edge(DisplayState.Perimeter[k]));
            var v=new[]{new Vector3(0,1.6f,0),new Vector3(-.7f,1.2f,.3f),new Vector3(.8f,1.1f,.4f),new Vector3(-.2f,.1f,0),new Vector3(.25f,.08f,.1f)};
            for(int k=0;k<5;k++)
            {
                var pair=DisplayState.Midline(k);Assert.AreEqual(DisplayState.Perimeter[k],pair.edgeA);Assert.AreEqual(DisplayState.Perimeter[(k+1)%5],pair.edgeB);
                // Neighbouring perimeter edges share exactly one vertex, so each midline is parallel to a diagonal and half as long.
                var a=DisplayState.Edge(pair.edgeA);var b=DisplayState.Edge(pair.edgeB);
                var all=new List<int>{a.a,a.b,b.a,b.b};int shared=all.Find(x=>all.FindAll(y=>y==x).Count==2);all.RemoveAll(x=>x==shared);Assert.AreEqual(2,all.Count);
                var ends=DisplayState.MidlineEnds(v,k);
                Assert.Less(Vector3.Distance(ends.a,DisplayState.Midpoint(v,pair.edgeA)),1e-6f);Assert.Less(Vector3.Distance(ends.b,DisplayState.Midpoint(v,pair.edgeB)),1e-6f);
                Assert.That(Vector3.Distance(ends.a,ends.b),Is.EqualTo(Vector3.Distance(v[all[0]],v[all[1]])/2).Within(1e-6));
            }
            Assert.Throws<ArgumentOutOfRangeException>(()=>DisplayState.Midline(5));
        }
        // preset, vertices, perimeter edges, perimeter midpoint markers + midpoint lines
        [TestCase(4,true,false,false)] [TestCase(5,false,true,false)] [TestCase(6,false,true,true)] [TestCase(7,true,true,false)] [TestCase(8,true,true,true)]
        public void PilotPresetsShowExactlyTheIntendedElementsOnTheSelectedSideOnly(int preset,bool vertices,bool lines,bool midpoints)
        {
            foreach(bool side in new[]{false,true})
            {
                // Start from everything on, so a preset that fails to clear an element is caught.
                var s=new DisplayState();foreach(var x in AllElements())s.Set(x.side,x.element,x.index,true);
                string untouched=JsonUtility.ToJson(s.Side(!side));
                s.Preset(preset,side);
                for(int i=0;i<5;i++)Assert.AreEqual(vertices,s.Visible(side,DisplayElement.Vertex,i),"vertex "+i);
                for(int i=0;i<10;i++)
                {
                    bool perimeter=Array.IndexOf(DisplayState.Perimeter,i)>=0;
                    Assert.AreEqual(lines && perimeter,s.Visible(side,DisplayElement.Edge,i),"edge "+i);
                    Assert.AreEqual(midpoints && perimeter,s.Visible(side,DisplayElement.Midpoint,i),"midpoint "+i);
                }
                for(int i=0;i<5;i++)Assert.AreEqual(midpoints,s.Visible(side,DisplayElement.Midline,i),"midline "+i);
                Assert.AreEqual(untouched,JsonUtility.ToJson(s.Side(!side)),"An unlinked preset must leave the other side alone.");
            }
        }
        [Test] public void PilotPresetsFollowTheLinkSwitchAndRejectUnknownNumbers()
        {
            var s=new DisplayState();s.Link(true);s.Preset(8,true);
            Assert.AreEqual(JsonUtility.ToJson(s.other),JsonUtility.ToJson(s.self));Assert.IsTrue(s.self.midlines[0]);Assert.IsTrue(s.self.midpoints[DisplayState.Perimeter[0]]);
            Assert.AreEqual(9,DisplayState.PresetCount);Assert.AreEqual(DisplayState.PresetCount,DisplayState.PresetNames.Length);
            Assert.Throws<ArgumentOutOfRangeException>(()=>s.Preset(9,false));Assert.Throws<ArgumentOutOfRangeException>(()=>s.Preset(-1,false));
        }
        [Serializable] private sealed class VisualPayload {public DisplayState state;public Appearance appearance;}
        private static List<(double time,string type,string json)> ReadEvents(string path)
        {
            var result=new List<(double,string,string)>();var lines=File.ReadAllLines(path);
            for(int i=1;i<lines.Length;i++)
            {
                string line=lines[i];int first=line.IndexOf(',');int typeEnd=line.IndexOf("\",\"",first,StringComparison.Ordinal);
                string type=line.Substring(first+2,typeEnd-first-2);string json=line.Substring(typeEnd+3,line.Length-typeEnd-4).Replace("\"\"","\"");
                result.Add((Csv.Double(line.Substring(0,first)),type,json));
            }
            return result;
        }
        private sealed class TestSource:QueuedSource
        {
            public override void Start(){connected=true;}public override void Tick(double now){}
            public void Emit(RawFrame f){Enqueue(f);}public override void Dispose(){connected=false;}
        }
        [Test] public void MidpointChangesAreLoggedAtStartAsEventsAndInTheRenderStateNumber()
        {
            var cfg=new AppConfig{skeleton=Skeleton.Mock(),input=InputKind.Synthetic,performerId="MOCK"};
            cfg.display.Set(true,DisplayElement.Midpoint,4,true);cfg.appearance.midpointDiameter=.025f;
            var clock=new SessionClock();using(var engine=new SessionEngine(cfg,clock,directory,.3f))
            {
                var source=new TestSource();engine.Connect(source);source.Emit(RawFrame.Identity(Vector3.up,100));engine.Tick(clock.Now,Vector3.up,Quaternion.identity,true);
                engine.SetManualAlignment(default);engine.BeginRecording();int startRevision=cfg.display.revision;
                engine.LogRender(clock.Now,Vector3.up,Quaternion.identity,true);
                engine.ChangeDisplay(s=>s.Set(false,DisplayElement.Midpoint,0,true));int afterMidpoint=cfg.display.revision;
                engine.LogRender(clock.Now,Vector3.up,Quaternion.identity,true);
                engine.ChangeMidpointColor(true,Color.yellow);int afterColor=cfg.display.revision;
                engine.LogRender(clock.Now,Vector3.up,Quaternion.identity,true);engine.Stop();
                Assert.Greater(afterMidpoint,startRevision);Assert.Greater(afterColor,afterMidpoint);

                // Trial-start state: the settings snapshot taken when the session opened.
                var saved=JsonUtility.FromJson<SessionMetadata>(File.ReadAllText(Path.Combine(engine.LastSavedDirectory,"meta.json")));
                Assert.IsTrue(saved.settings.display.other.midpoints[4]);Assert.IsFalse(saved.settings.display.self.midpoints[0],"Start state must not include later changes.");
                Assert.AreEqual(startRevision,saved.settings.display.revision);Assert.AreEqual(.025f,saved.settings.appearance.midpointDiameter);
                Assert.AreEqual(Color.white,saved.settings.appearance.otherMidpointColor);

                // Change events carry the whole state after the change, including midpoints and their appearance.
                var events=ReadEvents(Path.Combine(engine.LastSavedDirectory,"events.csv"));
                var changed=JsonUtility.FromJson<VisualPayload>(events.Find(x=>x.type=="display_changed").json);
                Assert.IsTrue(changed.state.self.midpoints[0]);Assert.IsTrue(changed.state.other.midpoints[4]);Assert.AreEqual(afterMidpoint,changed.state.revision);
                Assert.AreEqual(.025f,changed.appearance.midpointDiameter);
                var recolored=JsonUtility.FromJson<VisualPayload>(events.Find(x=>x.type=="color_changed").json);
                Assert.AreEqual(Color.yellow,recolored.appearance.otherMidpointColor);Assert.AreEqual(afterColor,recolored.state.revision);

                // Each render row names the display state that was on screen.
                var rows=File.ReadAllLines(Path.Combine(engine.LastSavedDirectory,"render_frames.csv"));int column=Array.IndexOf(rows[0].Split(','),"display_state_id");
                Assert.AreEqual(startRevision.ToString(),rows[1].Split(',')[column]);Assert.AreEqual(afterMidpoint.ToString(),rows[2].Split(',')[column]);Assert.AreEqual(afterColor.ToString(),rows[3].Split(',')[column]);
            }
        }
        [Test] public void BodyViewShowsMidpointMarkersAtExplicitSizeOnTheDisplayedMidpoints()
        {
            var shader=Shader.Find("Unlit/Color");Assert.IsNotNull(shader);
            var go=new GameObject("BodyView test");
            try
            {
                var view=go.AddComponent<BodyView>();view.unlitShader=shader;
                var positions=new[]{new Vector3(0,1.6f,0),new Vector3(-.7f,1.2f,.3f),new Vector3(.8f,1.1f,.4f),new Vector3(-.2f,.1f,0),new Vector3(.25f,.08f,.1f)};
                var state=new DisplayState();var appearance=new Appearance{midpointDiameter=.02f,otherMidpointColor=Color.red};
                // Partner side: midpoint 4 (left hand – right hand) on with its edge off; edge 0 on with its midpoint off.
                // Midline 3 joins the midpoints of left foot–left hand and left hand–head; its own end markers stay off.
                state.Set(true,DisplayElement.Midpoint,4,true);state.Set(true,DisplayElement.Edge,0,true);state.Set(true,DisplayElement.Midline,3,true);
                view.Apply(positions,state,true,appearance,true);
                for(int i=0;i<5;i++)
                {
                    var line=view.MidlineLine(i);var ends=DisplayState.MidlineEnds(positions,i);Assert.AreEqual(i==3,line.enabled,"midline "+i);
                    Assert.Less(Vector3.Distance(line.GetPosition(0),ends.a),1e-6f);Assert.Less(Vector3.Distance(line.GetPosition(1),ends.b),1e-6f);
                    // Same width and same material (hence color) as the edges.
                    Assert.AreEqual(appearance.edgeWidth,line.startWidth);Assert.AreEqual(appearance.edgeWidth,line.endWidth);Assert.AreSame(view.EdgeLine(0).sharedMaterial,line.sharedMaterial);
                }
                for(int i=0;i<10;i++)
                {
                    Assert.AreEqual(i==4,view.MidpointMarker(i).gameObject.activeSelf,"midpoint "+i);Assert.AreEqual(i==0,view.EdgeLine(i).enabled,"edge "+i);
                    Assert.Less(Vector3.Distance(view.MidpointMarker(i).position,DisplayState.Midpoint(positions,i)),1e-6f);
                    Assert.Less(Vector3.Distance(Vector3.one*.02f,view.MidpointMarker(i).lossyScale),1e-7f,"Marker size must be the configured diameter, not Unity's 1 m default.");
                }
                for(int i=0;i<5;i++){Assert.IsTrue(view.VertexMarker(i).gameObject.activeSelf);Assert.Less(Vector3.Distance(Vector3.one*appearance.sphereDiameter,view.VertexMarker(i).lossyScale),1e-7f);}
                Assert.AreEqual(Color.red,view.MidpointColor);
                // The own side uses its own state and color; nothing of the partner's leaks over.
                view.Apply(positions,state,false,appearance,true);
                for(int i=0;i<10;i++)Assert.IsFalse(view.MidpointMarker(i).gameObject.activeSelf);Assert.AreEqual(appearance.selfMidpointColor,view.MidpointColor);
                for(int i=0;i<5;i++)Assert.IsFalse(view.MidlineLine(i).enabled);
                // Hidden phases (e.g. the partner during the baseline) hide every marker regardless of state.
                view.Apply(positions,state,true,appearance,false);
                for(int i=0;i<10;i++)Assert.IsFalse(view.MidpointMarker(i).gameObject.activeSelf);
                for(int i=0;i<5;i++)Assert.IsFalse(view.MidlineLine(i).enabled);
            }
            finally{UnityEngine.Object.DestroyImmediate(go);}
        }
    }
}
