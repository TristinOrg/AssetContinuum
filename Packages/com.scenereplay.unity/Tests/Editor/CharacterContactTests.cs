using System;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class CharacterContactTests
    {
        [TestCase(true)]
        [TestCase(false)]
        public void SameSkinRegionsUseSampledPoseAndOriginalTriangleIndices(bool byBone)
        {
            using var sample=new SkinnedSample();
            var previous=Selection.objects;
            int scenes=EditorSceneManager.previewSceneCount;
            var folder=AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets","ContactRegions"));
            Assert.IsNotEmpty(folder);
            try
            {
                // Move the upper triangle down through the lower one only in the sampled pose.
                sample.Mesh.subMeshCount=2;
                sample.Mesh.SetTriangles(new[]{0,1,2},0);
                sample.Mesh.SetTriangles(new[]{3,4,5},1);
                var clip=new AnimationClip { name="Bend" };
                AssetDatabase.CreateAsset(clip,folder+"/Bend.anim");
                AnimationUtility.SetEditorCurve(clip,EditorCurveBinding.FloatCurve("Hips/Head",typeof(Transform),
                    "m_LocalPosition.y"),AnimationCurve.Linear(0,.625f,1,-.625f));
                sample.Root.AddComponent<Animator>().runtimeAnimatorController=
                    AnimatorController.CreateAnimatorControllerAtPathWithClip(folder+"/Bend.controller",clip);
                var q=JObject.Parse("{'mode':'character','action':'preview',"+
                    "'edits':[{'kind':'pose','bone':'Head','euler':[0,0,12]}],"+
                    "'motionCheck':{'clip':'Bend','seconds':0,'requireClear':true}}");
                var options=q["motionCheck"];
                var pair=JArray.Parse(byBone ?
                    "[{'path':'.','bones':['Head']},{'path':'.','bones':['Hips']}]" :
                    "[{'path':'.','submesh':1},{'path':'.','submesh':0}]");
                options["contacts"]=pair;
                JObject Call()=>UnityModelAgent.Run(sample.Root,q.ToString());
                Assert.IsNotNull(Call()["ticket"]);
                options["seconds"]=1;
                var blocked=Call();
                Assert.IsNull(blocked["ticket"]);
                var report=blocked["motionCheck"]["contacts"];
                Assert.IsTrue((bool)report["intersects"]);
                Assert.AreEqual(1,(int)report["firstTriangle"]);
                Assert.AreEqual(0,(int)report["secondTriangle"]);
                CollectionAssert.AreEqual(new[]{1,1},report["triangles"].ToObject<int[]>());
                foreach (var invalid in new[]{
                    "{'path':'.','bones':['Head','Hips']}", "{'path':'.','submesh':1}",
                    "{'path':'.','bones':['LeftHand']}", "{'path':'.','bones':['Hips','Hips']}",
                    "{'path':'.','bones':['0']}", "{'path':'.','submesh':0.5}", "{'path':'.','submesh':2}",
                    "{'path':'.','submesh':0,'bones':['Hips']}", "{'path':'.','other':0}"})
                {
                    pair[1]=JObject.Parse(invalid);
                    Assert.Throws<ArgumentException>(()=>Call(),invalid);
                }
                if (byBone)
                {
                    // Only two vertices of the upper triangle still have a Head owner.
                    pair[1]=JObject.Parse("{'path':'.','bones':['Hips']}");
                    var weights=sample.Mesh.boneWeights;
                    weights[3]=weights[0];
                    sample.Mesh.boneWeights=weights;
                    StringAssert.Contains("no usable triangles",Assert.Throws<ArgumentException>(()=>Call()).Message);
                }
                Assert.AreEqual(1,sample.Root.GetComponentsInChildren<SkinnedMeshRenderer>().Length);
                Assert.AreEqual(.625f,sample.Head.localPosition.y);
                Assert.AreEqual(Quaternion.identity,sample.Head.localRotation);
                Assert.AreEqual(scenes,EditorSceneManager.previewSceneCount);
            }
            finally
            {
                Selection.objects=previous;
                AssetDatabase.DeleteAsset(folder);
            }
        }

        [TestCase("crossing",true)]
        [TestCase("coplanar",true)]
        [TestCase("boundsOnly",false)]
        public void ContactsUseSampledSkinAndProtectPreview(string shape,bool hit)
        {
            using var sample=new SkinnedSample();
            var previous=Selection.objects;
            var folder=AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets","ContactFixture"));
            Assert.IsNotEmpty(folder);
            var mesh=new Mesh();
            int scenes=EditorSceneManager.previewSceneCount;
            try
            {
                var root=sample.Root;
                var joint=new GameObject("CuffJoint").transform;
                joint.SetParent(root.transform,false);
                var cuff=new GameObject("Cuff").AddComponent<SkinnedMeshRenderer>();
                cuff.transform.SetParent(root.transform,false);
                var weight=new BoneWeight { boneIndex0=0,weight0=1 };
                // The lower body triangle narrows towards y=1. The third candidate
                // overlaps its box but is entirely outside the sloping right edge.
                mesh.vertices=shape switch {
                    "crossing"=>new[]{new Vector3(0,.2f,-.1f),new Vector3(0,.2f,.1f),new Vector3(0,.45f,0)},
                    "coplanar"=>new[]{new Vector3(-.05f,.2f,0),new Vector3(.05f,.2f,0),new Vector3(0,.4f,0)},
                    _=>new[]{new Vector3(.11f,.7f,0),new Vector3(.15f,.7f,0),new Vector3(.12f,.8f,0)}
                };
                mesh.triangles=new[]{0,1,2};
                mesh.bindposes=new[]{Matrix4x4.identity};
                mesh.boneWeights=new[]{weight,weight,weight};
                cuff.bones=new[]{joint};
                cuff.rootBone=joint;
                cuff.sharedMesh=mesh;
                joint.localPosition=Vector3.forward;
                root.transform.SetPositionAndRotation(new Vector3(12,8,25),Quaternion.Euler(20,53,7));
                var clip=new AnimationClip { name="Reach" };
                AssetDatabase.CreateAsset(clip,folder+"/Reach.anim");
                AnimationUtility.SetEditorCurve(clip,EditorCurveBinding.FloatCurve("CuffJoint",typeof(Transform),
                    "m_LocalPosition.z"),AnimationCurve.Linear(0,1,1,0));
                root.AddComponent<Animator>().runtimeAnimatorController=
                    AnimatorController.CreateAnimatorControllerAtPathWithClip(folder+"/Reach.controller",clip);
                var request=JObject.Parse("{'mode':'character','action':'preview',"+
                    "'edits':[{'kind':'pose','bone':'Head','euler':[0,0,12]}],"+
                    "'motionCheck':{'clip':'Reach','seconds':0,'contacts':['.','Cuff'],'requireClear':true}}");
                JObject Call()=>UnityModelAgent.Run(root,request.ToString());
                var options=request["motionCheck"];
                Assert.IsNotNull(Call()["ticket"]);
                ((JObject)options).Remove("seconds");
                options["fps"]=12;
                var scan=Call();
                Assert.AreEqual(13,(int)scan["motionCheck"]["samples"]);
                Assert.AreEqual(hit,scan["ticket"]==null);
                Assert.AreEqual(hit,(int)scan["motionCheck"]["contactSamples"]>0);
                if (hit) Assert.Greater((float)scan["motionCheck"]["firstFailure"]["seconds"],0);
                options["requireClear"]=false;
                options["requireNoNewContact"]=true;
                var compare=Call();
                Assert.AreEqual((int)scan["motionCheck"]["contactSamples"],(int)compare["motionCheck"]["originalContactSamples"]);
                Assert.AreEqual(0,(int)compare["motionCheck"]["newContactSamples"]);
                Assert.IsNotNull(compare["ticket"]);
                options["requireClear"]=true;
                options["fps"]=0;
                Assert.Throws<ArgumentException>(()=>Call());
                ((JObject)options).Remove("fps");
                options["seconds"]=1;
                var plan=Call();
                var report=plan["motionCheck"]["contacts"];
                Assert.AreEqual(hit,(bool)report["intersects"]);
                Assert.Greater((int)report["pairsTested"],0);
                Assert.AreEqual(hit,plan["ticket"]==null);
                if (hit)
                {
                    Assert.AreEqual(0,(int)report["firstTriangle"]);
                    Assert.AreEqual(0,(int)report["secondTriangle"]);
                    request["action"]="edit";
                    Assert.Throws<InvalidOperationException>(()=>Call());
                    request["action"]="preview";
                    options["requireClear"]=false;
                    Assert.IsNotNull(Call()["ticket"]);
                }
                foreach (string path in new[]{".","Missing"})
                {
                    options["contacts"][1]=path;
                    Assert.Throws<ArgumentException>(()=>Call());
                }
                Assert.AreEqual(Vector3.forward,joint.localPosition);
                Assert.AreEqual(Quaternion.identity,sample.Head.localRotation);
                Assert.AreSame(mesh,cuff.sharedMesh);
                Assert.AreEqual(scenes,EditorSceneManager.previewSceneCount);
            }
            finally
            {
                Selection.objects=previous;
                Object.DestroyImmediate(mesh);
                AssetDatabase.DeleteAsset(folder);
            }
        }
    }
}
