using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace SceneReplay.Unity.Tests
{
    public sealed class UnityCharacterSurfacesTests
    {
        private readonly Stack<Object> created=new();
        private T Own<T>(T obj) where T:Object { created.Push(obj); return obj; }

        private GameObject root;
        private SkinnedMeshRenderer skin;
        private Mesh mesh;
        private Transform head;
        private Material material;

        private static Transform Child(Transform parent,string name)
        {
            var t=new GameObject(name).transform;
            t.SetParent(parent,false);
            return t;
        }

        [SetUp]
        public void SetUp()
        {
            root=Own(new GameObject("Unlabelled"));
            var spine=Child(root.transform,"Spine");
            head=Child(spine,"Head");
            var branch=Child(head,"aux");
            var eye=Child(head,"LeftEye");
            var bones=new[]{branch,eye,spine};
            mesh=Own(new Mesh {
                vertices=Enumerable.Range(0,3).SelectMany(i=>new[]{Vector3.zero,Vector3.up,Vector3.forward}
                    .Select(p=>p+i*Vector3.right)).ToArray(),
                bindposes=bones.Select(t=>t.worldToLocalMatrix).ToArray(),
                boneWeights=Enumerable.Range(0,9).Select(i=>new BoneWeight { boneIndex0=i/3,weight0=1 }).ToArray(),
                subMeshCount=3
            });
            for (int i=0;i<3;i++) mesh.SetTriangles(new[]{3*i,3*i+1,3*i+2},i);
            skin=Child(root.transform,"Geo").gameObject.AddComponent<SkinnedMeshRenderer>();
            skin.sharedMesh=mesh;
            skin.bones=bones;
            material=Own(new Material(Shader.Find("Unlit/Texture")) { name="same" });
            skin.sharedMaterials=new[]{material,material,material};
        }

        [TearDown]
        public void TearDown()
        {
            while (created.Count>0) Object.DestroyImmediate(created.Pop());
        }

        private JObject Inspect()=>UnityCharacterSurfaces.Inspect(root);
        private static bool Has(JToken values,string key)=>values.Any(v=>(string)v==key);

        [Test]
        public void UsesLocalVertexInfluencesNotMaterialNamesOrSubmeshOrder()
        {
            var report=Inspect();
            Assert.AreEqual(3,(int)report["selectableCount"],report.ToString());
            var rows=report["surfaces"];
            Assert.IsTrue(Has(rows[0]["candidates"],"hair"));
            Assert.AreEqual("Head",(string)rows[0]["roles"][0]["role"]);
            Assert.AreEqual(0,(double)rows[0]["roles"][0]["directShare"]);
            Assert.AreEqual("name",(string)rows[0]["roles"][0]["source"]);
            Assert.IsTrue(Has(rows[1]["candidates"],"eyes"));
            Assert.IsTrue(Has(rows[2]["candidates"],"clothing"));
            material.name="hair";
            mesh.SetTriangles(new[]{6,7,8,6,8,7},0);
            var changed=Inspect()["surfaces"][0];
            Assert.AreEqual(3,(int)changed["vertices"]);
            Assert.AreEqual(2,(int)changed["triangles"]);
            Assert.IsTrue(Has(changed["candidates"],"clothing"));
            Assert.IsFalse(Has(changed["candidates"],"hair"));
            Assert.AreEqual("Geo",(string)changed["selector"]["path"]);
            Assert.AreEqual(0,(int)changed["selector"]["submesh"]);
        }

        [Test]
        public void MergedMeshOffersOnlyDirectDominantContactRegions()
        {
            mesh.triangles=Enumerable.Range(0,9).ToArray();
            skin.sharedMaterials=new[]{material};
            var row=Inspect()["surfaces"][0];
            Assert.IsTrue(Has(row["issues"],"mixedRegions"));
            Assert.IsFalse(row["candidates"].HasValues);
            var regions=row["contactRegions"];
            Assert.AreEqual(2,regions.Count());
            Assert.AreEqual("LeftEye",(string)regions[0]["selector"]["bones"][0]);
            Assert.AreEqual("Spine",(string)regions[1]["selector"]["bones"][0]);
            Assert.AreEqual(1,(int)row["unassignedTriangles"],"Helper influences are not directly addressable.");
        }

        [Test]
        public void RecognizesAuthoredAlphaCluesAndRefusesToAssumeRuntimeOverrides()
        {
            var texture=Own(new Texture2D(2,1,TextureFormat.RGBA32,false));
            material.mainTexture=texture;
            material.SetOverrideTag("RenderType","TransparentCutout");
            var row=Inspect()["surfaces"][1];
            Assert.AreEqual("cutout",(string)row["alphaMode"],row.ToString());
            Assert.IsTrue(Has(row["alphaEvidence"],"RenderType=TransparentCutout"));
            Assert.IsTrue((bool)row["texture"]["hasAlphaChannel"]);
            Assert.AreEqual(2,(int)row["texture"]["width"]);
            var block=new MaterialPropertyBlock();
            block.SetColor("_Color",Color.black);
            skin.SetPropertyBlock(block,1);
            row=Inspect()["surfaces"][1];
            Assert.AreEqual("unknown",(string)row["alphaMode"]);
            Assert.IsTrue(Has(row["issues"],"materialOverrides"));
            Assert.AreSame(texture,material.mainTexture);
            Assert.AreSame(material,skin.sharedMaterials[1]);
        }

        [Test]
        public void DuplicatePathsHiddenRenderersAndMissingMeshDoNotIssueSelectors()
        {
            Child(root.transform,"Geo").gameObject.AddComponent<MeshRenderer>();
            var report=Inspect();
            Assert.AreEqual(0,(int)report["selectableCount"]);
            Assert.IsTrue(Has(report["surfaces"][0]["issues"],"ambiguousPath"));
            Assert.AreEqual("missingMesh",(string)report["issues"].Last["issue"]);
            skin.name="Separate";
            skin.shadowCastingMode=ShadowCastingMode.ShadowsOnly;
            Assert.AreEqual(0,(int)Inspect()["visibleCount"]);
            skin.shadowCastingMode=ShadowCastingMode.On;
            skin.forceRenderingOff=true;
            Assert.AreEqual(0,(int)Inspect()["selectableCount"]);
            skin.forceRenderingOff=false;
            skin.gameObject.SetActive(false);
            Assert.AreEqual(0,(int)Inspect()["visibleCount"]);
        }

        [Test]
        public void DescribesStaticAttachmentsAndEveryExcessMaterialPassWithoutGuessingSkin()
        {
            var t=Child(head,"Adornment");
            var extra=Own(new Mesh { vertices=new[]{Vector3.zero,Vector3.up,Vector3.left},triangles=new[]{0,1,2} });
            t.gameObject.AddComponent<MeshFilter>().sharedMesh=extra;
            t.gameObject.AddComponent<MeshRenderer>().sharedMaterials=new[]{material,material};
            var row=Inspect()["surfaces"].Single(s=>(string)s["kind"]=="static");
            Assert.AreEqual("Spine/Head/Adornment",(string)row["path"]);
            Assert.IsFalse((bool)row["selectable"]);
            Assert.AreEqual("attachment",(string)row["basis"]);
            Assert.AreEqual(1,(int)row["extraPasses"][0]["slot"]);
            Assert.AreEqual("unknown",(string)row["alphaMode"]);
            Assert.IsFalse(row["candidates"].HasValues);
        }

        [Test]
        public void TransparentHeadBoundEyelidsAndJawAreNotHairButAnOpaqueCrownIsACandidate()
        {
            var eye=skin.bones[1];
            eye.localPosition=new Vector3(-.5f,0,1);
            Child(head,"RightEye").localPosition=new Vector3(.5f,0,1);
            var jaw=Child(head,"Jaw");
            skin.bones=new[]{head,eye,jaw};
            var weights=mesh.boneWeights;
            for (int i=3;i<6;i++) weights[i]=new BoneWeight { boneIndex0=0,weight0=1 };
            mesh.boneWeights=weights;
            mesh.bindposes=skin.bones.Select(t=>t.worldToLocalMatrix).ToArray();
            mesh.vertices=new[]{
                new Vector3(-.6f,1,0),new Vector3(.6f,1,0),new Vector3(0,1.2f,-.5f),
                new Vector3(-.6f,0,1),new Vector3(-.4f,0,1),new Vector3(-.5f,.1f,1),
                new Vector3(-.2f,-.7f,1),new Vector3(.2f,-.7f,1),new Vector3(0,-.5f,.8f)
            };
            var clear=Own(new Material(material));
            clear.SetOverrideTag("RenderType","Transparent");
            skin.sharedMaterials=new[]{material,clear,clear};
            var rows=Inspect()["surfaces"];
            Assert.IsTrue(Has(rows[0]["candidates"],"hair"),rows.ToString());
            Assert.IsTrue(Has(rows[0]["evidence"],"crownAndRear"));
            Assert.IsTrue(Has(rows[1]["evidence"],"eyeNeighborhood"));
            Assert.IsFalse(rows[1]["candidates"].HasValues);
            Assert.IsFalse(rows[2]["candidates"].HasValues);
        }

        [Test]
        public void SmallSecondaryInfluenceCanIdentifyOpaqueStrandsWithoutEyeCalibration()
        {
            var bones=skin.bones;
            bones[1]=head;
            skin.bones=bones;
            mesh.bindposes=bones.Select(t=>t.worldToLocalMatrix).ToArray();
            var weights=mesh.boneWeights;
            for (int i=0;i<3;i++)
                weights[i]=new BoneWeight { weight0=.97f,boneIndex0=1,weight1=.03f,boneIndex1=0 };
            mesh.boneWeights=weights;
            material.SetOverrideTag("RenderType","Opaque");
            var rows=Inspect()["surfaces"];
            Assert.IsTrue(Has(rows[0]["candidates"],"hair"),rows.ToString());
            Assert.IsTrue(Has(rows[0]["evidence"],"secondaryHeadJoints"));
            Assert.IsFalse(rows[1]["candidates"].HasValues);
        }

        [Test]
        public void SeparatesMorphDrivenSkinFromRigidUpperLayersOnTheSameRenderer()
        {
            var eye=skin.bones[1];
            eye.localPosition=new Vector3(-.5f,0,1);
            Child(head,"RightEye").localPosition=new Vector3(.5f,0,1);
            skin.bones=new[]{skin.bones[0],head,eye};
            mesh.bindposes=skin.bones.Select(t=>t.worldToLocalMatrix).ToArray();
            var weights=mesh.boneWeights;
            for (int i=3;i<9;i++) weights[i]=new BoneWeight { weight0=1,boneIndex0=1 };
            mesh.boneWeights=weights;
            mesh.vertices=new[]{
                Vector3.left,Vector3.right,Vector3.up,
                new Vector3(-.6f,1,0),new Vector3(.6f,1,0),new Vector3(0,1.2f,0),
                new Vector3(-.5f,1,.9f),new Vector3(.5f,1,.9f),new Vector3(0,1.1f,0)
            };
            // Nine unique samples, one behind the eye plane. The direct-bound upper layer
            // must draw evidence from a different submesh, not from its own bone weights.
            var points=mesh.vertices.Concat(Enumerable.Range(0,6).Select(i=>new Vector3(i*.1f,1.2f+i%3*.03f,1-i%2*.05f))).ToArray();
            mesh.vertices=points;
            mesh.boneWeights=weights.Concat(Enumerable.Repeat(new BoneWeight { weight0=1,boneIndex0=1 },6)).ToArray();
            mesh.SetTriangles(Enumerable.Range(6,9).ToArray(),2);
            var deltas=new Vector3[points.Length];
            deltas[3]=Vector3.right*.01f;
            for (int i=0;i<3;i++) mesh.AddBlendShapeFrame("Channel"+i,100,deltas,null,null);
            var rows=Inspect()["surfaces"];
            Assert.IsFalse(rows[1]["candidates"].HasValues,rows.ToString());
            Assert.IsTrue(Has(rows[1]["evidence"],"multiMorphSurface"));
            Assert.IsTrue(Has(rows[2]["candidates"],"hair"));
            Assert.IsTrue(Has(rows[2]["evidence"],"upperLayerWithSecondaryRig"));
        }

        [Test]
        public void CountsFifthInfluenceAndDoesNotAwardTiedOwnership()
        {
            var bones=skin.bones.Concat(new[]{Child(root.transform,"Hips"),Child(root.transform,"RightEye")}).ToArray();
            // SetBoneWeights needs a fresh influence layout on 2022.3.
            mesh=Own(new Mesh { vertices=mesh.vertices,triangles=Enumerable.Range(0,9).ToArray(),
                bindposes=bones.Select(t=>t.worldToLocalMatrix).ToArray() });
            skin.sharedMesh=mesh;
            skin.bones=bones;
            skin.sharedMaterials=new[]{material};
            using var counts=new NativeArray<byte>(Enumerable.Repeat((byte)5,9).ToArray(),Allocator.Temp);
            using var values=new NativeArray<BoneWeight1>(Enumerable.Range(0,9).SelectMany(_=>
                new[]{.3f,.3f,.2f,.15f,.05f}.Select((weight,i)=>new BoneWeight1 { weight=weight,boneIndex=i })).ToArray(),Allocator.Temp);
            mesh.SetBoneWeights(counts,values);
            var row=Inspect()["surfaces"][0];
            Assert.AreEqual(.05,(double)row["roles"].Single(r=>(string)r["role"]=="RightEye")["share"],.0001);
            Assert.AreEqual(3,(int)row["unassignedTriangles"]);
        }
    }
}
