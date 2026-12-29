using System;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class HeadProportionTests
    {
        [Test]
        public void NeckLiftRequiresNeckAndKeepsParentFixed()
        {
            using var sample=new SkinnedSample();
            var edit=JArray.Parse("[{'kind':'neckLift','meters':0.04}]");
            Assert.Throws<ArgumentException>(()=>UnityCharacterEdits.Apply(sample.Root,edit));
            var neck=new GameObject("Neck").transform;
            neck.SetParent(sample.Hips,false);
            neck.position=sample.Head.position-Vector3.up*.1f;
            sample.Head.SetParent(neck,true);
            var start=sample.Head.position;
            Undo.IncrementCurrentGroup();
            UnityCharacterEdits.Apply(sample.Root,edit);
            Assert.AreEqual(.04f,sample.Head.position.y-start.y,.00001f);
            Assert.AreEqual(.1f,start.y-neck.position.y,.00001f);
            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            Assert.AreEqual(start,sample.Head.position);
        }

        [TestCase(true,false)]
        [TestCase(false,false)]
        [TestCase(true,true)]
        public void OnlyRealEyeInfluenceLocatesTheChinAboveHairEnds(bool useEyes,bool duplicate=false)
        {
            using var sample=new SkinnedSample();
            var selection=Selection.objects;
            Transform Joint(string label)
            {
                var bone=new GameObject(label).transform;
                bone.SetParent(sample.Head,false);
                return bone;
            }
            var bones=new[]{sample.Head,Joint("LeftEye"),Joint("RightEye"),Joint("Accessory")};
            Mesh Surface(string name,float low,float high,int driver,bool eyes)
            {
                var go=new GameObject(name);
                go.transform.SetParent(sample.Root.transform,false);
                var skin=go.AddComponent<SkinnedMeshRenderer>();
                skin.bones=bones;
                skin.rootBone=sample.Head;
                BoneWeight W(int index)=>new BoneWeight { boneIndex0=index, weight0=1 };
                var rigid=W(driver);
                var mesh=new Mesh {
                    vertices=new[]{Vector3.up*low,new Vector3(.1f,high),new Vector3(-.1f,high),
                        new Vector3(-.03f,1.6f),new Vector3(.03f,1.6f),Vector3.up*1.62f},
                    triangles=new[]{0,1,2,3,4,5},
                    bindposes=System.Array.ConvertAll(bones,b=>b.worldToLocalMatrix),
                    boneWeights=new[]{rigid,rigid,rigid,eyes?W(1):rigid,eyes?W(2):rigid,rigid}
                };
                mesh.AddBlendShapeFrame("A",100,new Vector3[6],null,null);
                skin.sharedMesh=mesh;
                return mesh;
            }
            var a=Surface("A",1.5f,1.7f,0,useEyes);
            var b=Surface("B",1.2f,1.8f,duplicate ? 0 : 3,duplicate);
            try
            {
                var pos=sample.Head.position;
                const string edit="{'mode':'character','action':'edit','edits':[{'kind':'headRatio','heads':5,'widthFactor':1.05}]}";
                if (duplicate)
                {
                    StringAssert.Contains("ambiguous facial",Assert.Throws<ArgumentException>(()=>
                        UnityModelAgent.Run(sample.Root,edit)).Message);
                    Assert.AreEqual(pos,sample.Head.position);
                    Assert.AreEqual(Vector3.one,sample.Head.localScale);
                    return;
                }
                var result=UnityModelAgent.Run(sample.Root,edit)["changes"][0];
                Assert.AreEqual(1.05f,sample.Head.localScale.x/sample.Head.localScale.y,.0001f);
                Assert.AreEqual(useEyes ? "face" : "envelope",(string)result["chinSource"]);
                Assert.AreEqual(useEyes ? 6f : 3f,(float)result["before"],.001f);
                Assert.AreEqual(5f,(float)result["after"],.01f);
                Assert.AreEqual(0f,(float)result["chinDrift"],.0001f);
                Undo.PerformUndo();
                Assert.AreEqual(pos,sample.Head.position);
                Assert.AreEqual(Vector3.one,sample.Head.localScale);
            }
            finally
            {
                Selection.objects=selection;
                Object.DestroyImmediate(a);
                Object.DestroyImmediate(b);
            }
        }

        [TestCase(3.5f)]
        [TestCase(5f)]
        public void FitsBakedHeadAndPreservesCollar(float heads)
        {
            using var sample=new SkinnedSample();
            var root=sample.Root;
            var selection=Selection.objects;
            try
            {
                var head=sample.Head;
                var initial=head.localScale;
                var position=head.position;
                var command=new JObject { ["mode"]="character",["action"]="preview",
                    ["edits"]=new JArray(new JObject { ["kind"]="headRatio",["heads"]=heads }) };
                var plan=UnityModelAgent.Run(root,command.ToString());
                Assert.AreEqual(initial,head.localScale);
                var result=UnityModelAgent.Run(root,"{'mode':'character','action':'apply','ticket':'"+plan["ticket"]+"'}");
                Assert.AreEqual(heads,(float)result["changes"][0]["after"],.02);
                Assert.Less(Mathf.Abs((float)result["changes"][0]["chinDrift"]),.002);
                Assert.AreEqual(3,(int)result["verification"]["movedVertices"]);
                Assert.AreEqual(0,(float)result["changes"][0]["floorDrift"],.0001f);
                Assert.AreSame(sample.Mesh,sample.Skin.sharedMesh);
                Undo.PerformUndo();
                Assert.AreEqual(initial,head.localScale);
                Assert.AreEqual(position,head.position);
            }
            finally { Selection.objects=selection; }
        }

        [Test]
        public void WardrobeRequiresMatchingAuthoredChannels()
        {
            var root=new GameObject("Wardrobe");
            var mesh=new Mesh();
            var selection=Selection.objects;
            try
            {
                mesh.vertices=new[]{Vector3.zero,Vector3.right,Vector3.up};
                mesh.triangles=new[]{0,1,2};
                mesh.AddBlendShapeFrame("Width",100,new[]{Vector3.zero,Vector3.right,Vector3.zero},null,null);
                SkinnedMeshRenderer Add(string name)
                {
                    var go=new GameObject(name);
                    go.transform.SetParent(root.transform);
                    var s=go.AddComponent<SkinnedMeshRenderer>();
                    s.sharedMesh=mesh;
                    return s;
                }
                var body=Add("Body");
                const string request="{'mode':'character','action':'edit','edits':[{'kind':'wardrobe','name':'Width','weight':30}]}";
                Assert.Throws<ArgumentException>(()=>UnityModelAgent.Run(root,request));
                var shirt=Add("Shirt");
                UnityModelAgent.Run(root,request);
                Assert.AreEqual(30,shirt.GetBlendShapeWeight(0));
                Assert.AreEqual(30,body.GetBlendShapeWeight(0));
                Undo.PerformUndo();
                Assert.AreEqual(0,shirt.GetBlendShapeWeight(0));
                Assert.AreEqual(0,body.GetBlendShapeWeight(0));
            }
            finally { Selection.objects=selection; Object.DestroyImmediate(root); Object.DestroyImmediate(mesh); }
        }
    }
}
