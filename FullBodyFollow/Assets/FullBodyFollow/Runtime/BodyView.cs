using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace FullBodyFollow
{
    public sealed class BodyView : MonoBehaviour
    {
        public Shader unlitShader;
        private readonly Transform[] spheres=new Transform[5];
        private readonly LineRenderer[] edges=new LineRenderer[10];
        private readonly Transform[] midpoints=new Transform[10];
        private readonly LineRenderer[] midlines=new LineRenderer[5];
        private Material material,midpointMaterial;
        public void Initialize()
        {
            if(material!=null)return;
            if(unlitShader==null)throw new InvalidOperationException("BodyView unlit shader is missing.");
            material=new Material(unlitShader);midpointMaterial=new Material(unlitShader);
            for(int i=0;i<5;i++)spheres[i]=Marker(DisplayState.VertexNames[i],material);
            for(int i=0;i<10;i++)edges[i]=Line("Edge "+i);
            for(int i=0;i<10;i++)midpoints[i]=Marker("Midpoint "+i,midpointMaterial);
            for(int i=0;i<5;i++)midlines[i]=Line("Midpoint line "+i);
        }
        private Transform Marker(string label,Material shared)
        {
            var go=GameObject.CreatePrimitive(PrimitiveType.Sphere);go.name=label;go.transform.SetParent(transform,false);
            DestroySafely(go.GetComponent<Collider>());var r=go.GetComponent<MeshRenderer>();r.sharedMaterial=shared;r.shadowCastingMode=ShadowCastingMode.Off;r.receiveShadows=false;go.SetActive(false);
            return go.transform;
        }
        private LineRenderer Line(string label)
        {
            var go=new GameObject(label);go.transform.SetParent(transform,false);var line=go.AddComponent<LineRenderer>();
            line.positionCount=2;line.useWorldSpace=true;line.sharedMaterial=material;line.shadowCastingMode=ShadowCastingMode.Off;line.receiveShadows=false;line.numCapVertices=6;line.enabled=false;
            return line;
        }
        public void Apply(Vector3[] positions,DisplayState state,bool other,Appearance appearance,bool shown)
        {
            Initialize();material.color=other?appearance.otherColor:appearance.selfColor;
            midpointMaterial.color=other?appearance.otherMidpointColor:appearance.selfMidpointColor;
            for(int i=0;i<5;i++)
            {
                spheres[i].gameObject.SetActive(shown && state.Visible(other,DisplayElement.Vertex,i));spheres[i].position=positions[i];spheres[i].localScale=Vector3.one*appearance.sphereDiameter;
            }
            for(int i=0;i<10;i++)
            {
                var pair=DisplayState.Edge(i);var line=edges[i];line.enabled=shown && state.Visible(other,DisplayElement.Edge,i);
                line.startWidth=line.endWidth=appearance.edgeWidth;line.SetPosition(0,positions[pair.a]);line.SetPosition(1,positions[pair.b]);
                // The marker sits on the displayed edge's midpoint whether or not the edge itself is drawn.
                midpoints[i].gameObject.SetActive(shown && state.Visible(other,DisplayElement.Midpoint,i));
                midpoints[i].position=DisplayState.Midpoint(positions,i);midpoints[i].localScale=Vector3.one*appearance.midpointDiameter;
            }
            for(int i=0;i<5;i++)
            {
                // Midpoint lines look exactly like edges: same width, same side color.
                var ends=DisplayState.MidlineEnds(positions,i);var line=midlines[i];line.enabled=shown && state.Visible(other,DisplayElement.Midline,i);
                line.startWidth=line.endWidth=appearance.edgeWidth;line.SetPosition(0,ends.a);line.SetPosition(1,ends.b);
            }
        }
        // Inspection points for EditMode tests: what is actually switched on in the scene.
        public Transform VertexMarker(int index)=>spheres[index];
        public LineRenderer EdgeLine(int index)=>edges[index];
        public Transform MidpointMarker(int index)=>midpoints[index];
        public LineRenderer MidlineLine(int index)=>midlines[index];
        public Color MidpointColor=>midpointMaterial.color;
        // Destroy is rejected outside play mode; EditMode tests build this view directly.
        private static void DestroySafely(UnityEngine.Object target)
        {
            if(target==null)return;
            if(Application.isPlaying)Destroy(target);else DestroyImmediate(target);
        }
        private void OnDestroy(){DestroySafely(material);DestroySafely(midpointMaterial);}
    }
}
