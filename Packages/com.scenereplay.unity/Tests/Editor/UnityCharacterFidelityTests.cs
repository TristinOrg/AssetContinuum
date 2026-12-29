using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using Unity.Collections;
using UnityEngine;

namespace SceneReplay.Unity.Tests
{
    public sealed class UnityCharacterFidelityTests
    {
        private readonly Stack<Object> created=new();
        private T Own<T>(T value) where T:Object { created.Push(value); return value; }

        [TearDown]
        public void TearDown()
        {
            while (created.Count>0) Object.DestroyImmediate(created.Pop());
        }

        private GameObject Character(bool reorder=false,float lastWeight=0.05f)
        {
            var root=Own(new GameObject(reorder ? "variant" : "source"));
            var joints=Enumerable.Range(0,5).Select(i=>{
                var t=new GameObject("joint"+i).transform;
                t.SetParent(root.transform,false);
                t.localPosition=i*Vector3.up;
                return t;
            }).ToArray();
            var mesh=Own(new Mesh {
                vertices=new[] { Vector3.zero,Vector3.right,Vector3.up },
                triangles=new[] {0,1,2}
            });
            mesh.bindposes=(reorder ? joints.Reverse() : joints).Select(t=>t.worldToLocalMatrix).ToArray();
            using var counts=new NativeArray<byte>(new byte[] {5,1,1},Allocator.Temp);
            using var weights=new NativeArray<BoneWeight1>(new[]{0.35f,0.25f,0.2f,0.2f-lastWeight,lastWeight,1,1}
                .Select((w,i)=>new BoneWeight1 { weight=w,boneIndex=reorder ? 4-i%5 : i%5 }).ToArray(),Allocator.Temp);
            mesh.SetBoneWeights(counts,weights);
            foreach (var channel in reorder ? new[]{"B","A"} : new[]{"A","B"})
                mesh.AddBlendShapeFrame(channel,100,new[]{Vector3.up,Vector3.zero,Vector3.zero},null,null);
            var skin=root.AddComponent<SkinnedMeshRenderer>();
            skin.sharedMesh=mesh;
            skin.bones=reorder ? joints.Reverse().ToArray() : joints;
            skin.rootBone=joints[0];
            skin.SetBlendShapeWeight(mesh.GetBlendShapeIndex("A"),42);
            skin.sharedMaterial=Own(new Material(Shader.Find("Unlit/Texture")));
            if (reorder)
            {
                joints[0].SetAsLastSibling();
                root.transform.position=Vector3.left;
                root.transform.rotation=Quaternion.Euler(0,60,0);
            }
            return root;
        }

        private static bool Has(JObject report,string category,string field,string section="changes") =>
            report[section].Any(item=>(string)item["category"]==category && ((string)item["field"]).Contains(field));

        [Test]
        public void IndependentCopiesWithReorderedBonesChannelsAndSiblingsCompareEqual()
        {
            var report=UnityCharacterFidelity.Compare(Character(),Character(true));
            Assert.AreEqual("unchanged",(string)report["status"],report.ToString());
            Assert.AreEqual(0,(int)report["unverifiedCount"]);
        }

        [Test]
        public void ChangedFifthInfluenceRestScaleBindPoseAndShapeAreIndependent()
        {
            var a=Character();
            var b=Character(true,0.02f);
            var skin=b.GetComponent<SkinnedMeshRenderer>();
            var mesh=skin.sharedMesh;
            skin.bones[0].localScale=Vector3.one*1.05f;
            var poses=mesh.bindposes;
            poses[1]=Matrix4x4.Scale(Vector3.one*1.02f);
            mesh.bindposes=poses;
            mesh.ClearBlendShapes();
            mesh.AddBlendShapeFrame("A",100,new[]{Vector3.right,Vector3.zero,Vector3.zero},null,null);
            skin.SetBlendShapeWeight(0,19);
            var report=UnityCharacterFidelity.Compare(a,b);
            Assert.IsTrue(Has(report,"rig","localScale"),report.ToString());
            Assert.IsTrue(Has(report,"skin","bindPose"));
            Assert.IsTrue(Has(report,"skin","weights"));
            Assert.IsTrue(Has(report,"blendShape","A.weight"));
            Assert.IsTrue(Has(report,"blendShape","A.frame[0].positions"));
            Assert.IsTrue(Has(report,"blendShape","B"));
            Assert.AreEqual(19,skin.GetBlendShapeWeight(0));
            Assert.AreSame(mesh,skin.sharedMesh);
        }

        [Test]
        public void RetopologyStillChecksMaterialsAndChannelsButDoesNotCompareIndexedData()
        {
            var a=Character();
            var b=Character();
            var skin=b.GetComponent<SkinnedMeshRenderer>();
            skin.sharedMesh.triangles=new[]{2,1,0};
            skin.SetBlendShapeWeight(1,10);
            skin.sharedMaterial.mainTextureOffset=Vector2.up;
            var report=UnityCharacterFidelity.Compare(a,b);
            Assert.IsTrue(Has(report,"geometry","indices"),report.ToString());
            Assert.IsTrue(Has(report,"geometry","correspondence","unverified"));
            Assert.IsTrue(Has(report,"skin","weights","unverified"));
            Assert.IsTrue(Has(report,"blendShape","deltas","unverified"));
            Assert.IsTrue(Has(report,"blendShape","B.weight"));
            Assert.IsTrue(Has(report,"material","_MainTex.offset"));
        }

        [Test]
        public void TextureContentIsIndependentOfNamesAndObjectReferencesAndDoesNotReplaceMaterials()
        {
            var a=Character();
            var b=Character();
            Texture2D Assign(GameObject root)
            {
                var texture=Own(new Texture2D(1,1,TextureFormat.RGBA32,false));
                texture.SetPixel(0,0,Color.red);
                texture.Apply();
                root.GetComponent<SkinnedMeshRenderer>().sharedMaterial.mainTexture=texture;
                return texture;
            }
            Assign(a);
            var second=Assign(b);
            var original=b.GetComponent<SkinnedMeshRenderer>().sharedMaterial;
            Assert.AreEqual("unchanged",(string)UnityCharacterFidelity.Compare(a,b)["status"]);
            second.SetPixel(0,0,Color.blue);
            second.Apply();
            var report=UnityCharacterFidelity.Compare(a,b);
            Assert.IsTrue(Has(report,"texture","_MainTex.content"),report.ToString());
            Assert.AreSame(original,b.GetComponent<SkinnedMeshRenderer>().sharedMaterial);
            Assert.AreSame(second,original.mainTexture);
            Assert.AreEqual(Color.blue,second.GetPixel(0,0));
        }

        [Test]
        public void AmbiguousPathsAndExternalBindingsCannotPass()
        {
            var a=Character();
            var b=Character();
            foreach (var root in new[]{a,b})
            {
                new GameObject("joint0").transform.SetParent(root.transform,false);
                root.GetComponent<SkinnedMeshRenderer>().rootBone=Own(new GameObject("outside")).transform;
            }
            var report=UnityCharacterFidelity.Compare(a,b);
            Assert.AreEqual("inconclusive",(string)report["status"],report.ToString());
            Assert.IsTrue(Has(report,"hierarchy","path","unverified"));
            Assert.IsTrue(Has(report,"skin","rootBone","unverified"));
        }


        [Test]
        public void SameTopologyStaticAttachmentsReportOnlyChangedVertexStreams()
        {
            Mesh Attachment(GameObject root)
            {
                var go=new GameObject("attachment");
                go.transform.SetParent(root.transform,false);
                var mesh=Own(new Mesh {
                    vertices=new[] {Vector3.zero,Vector3.up,Vector3.left},
                    triangles=new[] {0,1,2}
                });
                mesh.SetUVs(7,new[]{Vector4.zero,Vector4.one,Vector4.zero});
                go.AddComponent<MeshFilter>().sharedMesh=mesh;
                go.AddComponent<MeshRenderer>().sharedMaterial=root.GetComponent<SkinnedMeshRenderer>().sharedMaterial;
                return mesh;
            }
            var a=Character();
            var b=Character();
            Attachment(a);
            var modified=Attachment(b);
            modified.vertices=new[]{Vector3.zero,Vector3.up*1.2f,Vector3.left};
            modified.SetUVs(7,new[]{Vector4.zero,Vector4.one,new Vector4(0,0,0,1)});
            var report=UnityCharacterFidelity.Compare(a,b);
            Assert.IsTrue(Has(report,"geometry","positions[1]"),report.ToString());
            Assert.IsTrue(Has(report,"geometry","uv7[2]"));
            Assert.AreEqual(2,(int)report["comparedRenderers"]);
            Assert.AreEqual(0,(int)report["unverifiedCount"]);
            Assert.IsTrue(report["changes"].All(change=>(string)change["path"]=="attachment" &&
                (int)change["changedVertices"]==1));
        }

        [Test]
        public void NonFiniteUvCannotBeSilentlyTreatedAsZero()
        {
            var a=Character();
            var b=Character();
            a.GetComponent<SkinnedMeshRenderer>().sharedMesh.SetUVs(1,new Vector2[3]);
            b.GetComponent<SkinnedMeshRenderer>().sharedMesh.SetUVs(1,new[]{new Vector2(float.NaN,0),Vector2.zero,Vector2.zero});
            var report=UnityCharacterFidelity.Compare(a,b);
            Assert.AreEqual("inconclusive",(string)report["status"],report.ToString());
            Assert.IsTrue(Has(report,"geometry","uv1","unverified"));
        }

        [Test]
        public void DetailBudgetDoesNotHideFailuresOrDependOnEnumerationOrder()
        {
            var a=Character();
            var b=Character();
            for (int i=0;i<100;i++) new GameObject("part"+i).transform.SetParent(b.transform,false);
            var report=UnityCharacterFidelity.Compare(a,b);
            Assert.AreEqual(100,(int)report["changeCount"],report.ToString());
            Assert.IsTrue((bool)report["truncated"]);
            Assert.LessOrEqual(report["changes"].Count(),64);
            b.transform.Find("part55").SetAsFirstSibling();
            Assert.IsTrue(JToken.DeepEquals(report,UnityCharacterFidelity.Compare(a,b)));
        }
    }
}
