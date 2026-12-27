using System;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    /// <summary>Two rigid triangles, one morph channel and a partial rig, shared by editor and reload tests.</summary>
    internal sealed class SkinnedSample : IDisposable
    {
        internal readonly GameObject Root=new("Skinned sample");
        internal readonly Transform Hips,Head;
        internal readonly SkinnedMeshRenderer Skin;
        internal readonly Mesh Mesh;

        internal SkinnedSample()
        {
            Hips=new GameObject("Hips").transform;
            Hips.SetParent(Root.transform,false);
            Hips.localPosition=Vector3.up;
            Head=new GameObject("Head").transform;
            Head.SetParent(Hips,false);
            Head.localPosition=Vector3.up*.625f;
            var lower=new BoneWeight { boneIndex0=0,weight0=1 };
            var upper=new BoneWeight { boneIndex0=1,weight0=1 };
            Mesh=new Mesh
            {
                name="Weighted sample",
                vertices=new[] { new Vector3(-.2f,0,0),new Vector3(.2f,0,0),Vector3.up,
                    new Vector3(-.1f,1.5f,0),new Vector3(.1f,1.5f,0),new Vector3(0,1.75f,0) },
                triangles=new[] { 0,1,2,3,4,5 },
                bindposes=new[] { Hips.worldToLocalMatrix,Head.worldToLocalMatrix },
                boneWeights=new[] { lower,lower,lower,upper,upper,upper }
            };
            var delta=new Vector3[Mesh.vertexCount];
            delta[3]=Vector3.up*.02f;
            Mesh.AddBlendShapeFrame("Smile",100,delta,null,null);
            Skin=Root.AddComponent<SkinnedMeshRenderer>();
            Skin.bones=new[] { Hips,Head };
            Skin.rootBone=Hips;
            Skin.sharedMesh=Mesh;
        }

        public void Dispose()
        {
            if (Root!=null) Object.DestroyImmediate(Root);
            if (Mesh!=null && !EditorUtility.IsPersistent(Mesh)) Object.DestroyImmediate(Mesh);
        }
    }
}
