using UnityEngine;

namespace FullBodyFollow
{
    /// <summary>
    /// The two eyes' world-to-eye view matrices and projection matrices for one render frame.
    /// These are logged as the primary record; the per-point in/out flags are derived from them.
    /// </summary>
    public struct EyeViews
    {
        public bool valid;
        public Matrix4x4 leftView,leftProjection,rightView,rightProjection;
        public Matrix4x4 View(bool right)=>right?rightView:leftView;
        public Matrix4x4 Projection(bool right)=>right?rightProjection:leftProjection;
    }
    public static class EyeMath
    {
        public const string XrSource="xr_stereo_camera",MockSource="mock_offset_from_camera",NoSource="none";
        /// <summary>World-to-eye matrix in Unity's camera convention (the eye looks along −z), as Camera.worldToCameraMatrix.</summary>
        public static Matrix4x4 ViewMatrix(Vector3 position,Quaternion rotation)=>
            Matrix4x4.Scale(new Vector3(1,1,-1))*Matrix4x4.TRS(position,rotation,Vector3.one).inverse;
        /// <summary>Editor mock: two viewpoints displaced sideways from one camera pose, sharing its projection.</summary>
        public static EyeViews Offset(Vector3 head,Quaternion rotation,float separation,Matrix4x4 projection)
        {
            Vector3 half=rotation*Vector3.right*(separation*.5f);
            return new EyeViews{valid=true,leftView=ViewMatrix(head-half,rotation),rightView=ViewMatrix(head+half,rotation),leftProjection=projection,rightProjection=projection};
        }
        /// <summary>
        /// True when the point lies inside the eye's view frustum: within the four side planes of the projection
        /// and between the near and far clip distances along the viewing axis. Depth is taken from the view matrix,
        /// so the result does not depend on the projection matrix's depth-range convention.
        /// This is the rendering frustum, which is wider than what the headset lenses actually show.
        /// </summary>
        public static bool Inside(Matrix4x4 view,Matrix4x4 projection,float near,float far,Vector3 world)
        {
            Vector4 eye=view*new Vector4(world.x,world.y,world.z,1);float depth=-eye.z;
            if(!(depth>=near && depth<=far))return false;
            Vector4 clip=projection*eye;
            return clip.w>0 && Mathf.Abs(clip.x)<=clip.w && Mathf.Abs(clip.y)<=clip.w;
        }
        /// <summary>The fifteen logged points of one side: five vertices, then the ten edge midpoints.</summary>
        public static Vector3[] LoggedPoints(Vector3[] vertices)
        {
            var points=new Vector3[DisplayState.VertexCount+DisplayState.EdgeCount];
            for(int i=0;i<DisplayState.VertexCount;i++)points[i]=vertices[i];
            for(int i=0;i<DisplayState.EdgeCount;i++)points[DisplayState.VertexCount+i]=DisplayState.Midpoint(vertices,i);
            return points;
        }
        public static bool[] Flags(EyeViews eyes,bool right,float near,float far,Vector3[] vertices)
        {
            var points=LoggedPoints(vertices);var flags=new bool[points.Length];
            if(!eyes.valid)return flags;
            for(int i=0;i<points.Length;i++)flags[i]=Inside(eyes.View(right),eyes.Projection(right),near,far,points[i]);
            return flags;
        }
    }
}
