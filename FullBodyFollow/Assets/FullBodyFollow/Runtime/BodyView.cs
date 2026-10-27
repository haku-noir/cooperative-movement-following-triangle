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
        private Material material;
        public void Initialize()
        {
            if(material!=null)return;
            if(unlitShader==null)throw new InvalidOperationException("BodyView unlit shader is missing.");
            material=new Material(unlitShader);
            for(int i=0;i<5;i++)
            {
                var go=GameObject.CreatePrimitive(PrimitiveType.Sphere);go.name=DisplayState.VertexNames[i];go.transform.SetParent(transform,false);
                Destroy(go.GetComponent<Collider>());spheres[i]=go.transform;var r=go.GetComponent<MeshRenderer>();r.sharedMaterial=material;r.shadowCastingMode=ShadowCastingMode.Off;r.receiveShadows=false;go.SetActive(false);
            }
            for(int i=0;i<10;i++)
            {
                var go=new GameObject("Edge "+i);go.transform.SetParent(transform,false);var line=go.AddComponent<LineRenderer>();
                line.positionCount=2;line.useWorldSpace=true;line.sharedMaterial=material;line.shadowCastingMode=ShadowCastingMode.Off;line.receiveShadows=false;line.numCapVertices=6;line.enabled=false;edges[i]=line;
            }
        }
        public void Apply(Vector3[] positions,DisplayState state,bool other,Appearance appearance,bool shown)
        {
            Initialize();material.color=other?appearance.otherColor:appearance.selfColor;
            for(int i=0;i<5;i++)
            {
                spheres[i].gameObject.SetActive(shown && state.Visible(other,false,i));spheres[i].position=positions[i];spheres[i].localScale=Vector3.one*appearance.sphereDiameter;
            }
            for(int i=0;i<10;i++)
            {
                var pair=DisplayState.Edge(i);var line=edges[i];line.enabled=shown && state.Visible(other,true,i);
                line.startWidth=line.endWidth=appearance.edgeWidth;line.SetPosition(0,positions[pair.a]);line.SetPosition(1,positions[pair.b]);
            }
        }
        private void OnDestroy(){if(material!=null)Destroy(material);}
    }
}
