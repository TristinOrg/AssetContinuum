using System.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class CharacterControllerTests
    {
        [Test]
        public void CompactReviewIdentifiesControllerClipsAndFlagsEditorOnlyPose()
        {
            using var sample=new SkinnedSample();
            var selection=Selection.objects;
            const string inspect="{'mode':'character','compact':true}";
            string path=AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets","ControllerTest"));
            Assert.IsNotEmpty(path);
            try
            {
                var animator=sample.Root.AddComponent<Animator>();
                Assert.IsNull(UnityModelAgent.Run(sample.Root,inspect)["analysis"]["animators"]);
                var clip=new AnimationClip { name="Lean" };
                clip.SetCurve("Hips/Head",typeof(Transform),"localPosition.y",AnimationCurve.Linear(0,1,1,2));
                AssetDatabase.CreateAsset(clip,path+"/Lean.anim");
                animator.runtimeAnimatorController=AnimatorController.CreateAnimatorControllerAtPathWithClip(
                    path+"/Sample.controller",clip);
                var info=UnityModelAgent.Run(sample.Root,inspect)["analysis"]["animators"].Single();
                Assert.AreEqual("Sample",(string)info["controller"]);
                Assert.AreEqual("Lean",(string)info["clips"][0]["name"]);
                Assert.AreEqual(1f,(float)info["clips"][0]["length"],.001f);
                Assert.IsTrue((bool)info["enabled"]);
                Assert.IsFalse((bool)info["humanoid"]);
                var plan=UnityModelAgent.Run(sample.Root,"{'mode':'character','action':'preview','compact':true,"+
                    "'edits':[{'kind':'pose','bone':'Head','euler':[0,20,0]}]}");
                Assert.AreEqual("editorPoseOnly",(string)plan["verification"]["animation"]);
                Assert.AreEqual(Quaternion.identity,sample.Head.localRotation);
                animator.enabled=false;
                Assert.IsFalse((bool)UnityModelAgent.Run(sample.Root,inspect)["analysis"]["animators"][0]["enabled"]);
                Assert.Throws<System.InvalidOperationException>(()=>UnityModelAgent.Run(sample.Root,
                    "{'mode':'character','action':'apply','ticket':'"+plan["ticket"]+"'}"));
            }
            finally
            {
                Selection.objects=selection;
                AssetDatabase.DeleteAsset(path);
            }
        }
    }
}
