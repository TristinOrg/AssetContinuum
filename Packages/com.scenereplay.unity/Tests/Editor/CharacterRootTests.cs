using System;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class CharacterRootTests
    {
        private SkinnedSample actor;
        private GameObject face;
        private SkinnedMeshRenderer skin;
        private Object[] previous;
        private const string Analyze="{'mode':'character','action':'analyze','compact':true}";

        [SetUp]
        public void Begin()
        {
            previous=Selection.objects;
            actor=new SkinnedSample();
            face=new GameObject("Face");
            face.transform.SetParent(actor.Root.transform,false);
            skin=face.AddComponent<SkinnedMeshRenderer>();
            skin.sharedMesh=actor.Mesh;
            skin.bones=actor.Skin.bones;
            skin.rootBone=actor.Hips;
            Object.DestroyImmediate(actor.Skin);
            Selection.activeGameObject=face;
        }

        [TearDown]
        public void End()
        {
            Selection.objects=previous;
            actor.Dispose();
        }

        private JObject Select(string id)=>UnityModelAgent.Run(face,
            new JObject { ["mode"]="character",["action"]="selectRoot",["rootId"]=id }.ToString());

        [TestCase(false)]
        [TestCase(true)]
        public void AnalyzeOnlySuggestsThenExplicitSelectionEnablesAnUndoableEdit(bool animator)
        {
            if (animator)
            {
                var owner=new GameObject("Container").transform;
                owner.SetParent(actor.Root.transform,false);
                face.transform.SetParent(owner,false);
                actor.Hips.SetParent(owner,false);
                actor.Root.AddComponent<Animator>();
            }
            var result=UnityModelAgent.Run(face,Analyze);
            var id=(string)result["rootHint"]["id"];
            Assert.AreEqual(UnitySessionId.Selector(actor.Root.transform),id);
            Assert.IsFalse((bool)result["analysis"]["skin"]["valid"]);
            Assert.AreSame(face,Selection.activeGameObject);
            Assert.Throws<ArgumentException>(()=>UnityModelAgent.Run(face,
                "{'mode':'character','action':'edit','edits':[{'kind':'blendShape','name':'Smile','weight':60}]}"));
            Assert.IsTrue((bool)Select(id)["selected"]);
            Assert.AreSame(actor.Root,Selection.activeGameObject);
            Assert.IsNull(UnityModelAgent.Run(actor.Root,Analyze)["rootHint"]);
            var plan=UnityModelAgent.Run(actor.Root,
                "{'mode':'character','action':'preview','edits':[{'kind':'blendShape','name':'Smile','weight':60}]}");
            Assert.AreEqual(0,skin.GetBlendShapeWeight(0));
            UnityModelAgent.Run(actor.Root,new JObject { ["mode"]="character",["action"]="apply",
                ["ticket"]=plan["ticket"] }.ToString());
            Assert.AreEqual(60,skin.GetBlendShapeWeight(0));
            Undo.PerformUndo();
            Assert.AreEqual(0,skin.GetBlendShapeWeight(0));
        }

        [Test]
        public void SameNameForeignIdAndChangedBindingsCannotExpandSelection()
        {
            using var other=new SkinnedSample();
            string id=(string)UnityModelAgent.Run(face,Analyze)["rootHint"]["id"];
            Assert.Throws<ArgumentException>(()=>Select(UnitySessionId.Selector(other.Root.transform)));
            skin.bones=other.Skin.bones;
            skin.rootBone=other.Hips;
            Assert.IsNull(UnityModelAgent.Run(face,Analyze)["rootHint"]);
            Assert.Throws<ArgumentException>(()=>Select(id));
            Assert.AreSame(face,Selection.activeGameObject);
        }

        [Test]
        public void MultipleRigsOrMultipleSelectionsHaveNoHint()
        {
            using var other=new SkinnedSample();
            Selection.objects=new Object[]{face,other.Root};
            Assert.IsNull(UnityModelAgent.Run(face,Analyze)["rootHint"]);
            Selection.activeGameObject=face;
            other.Root.transform.SetParent(actor.Root.transform,false);
            Assert.IsNull(UnityModelAgent.Run(face,Analyze)["rootHint"]);
            Assert.Throws<ArgumentException>(()=>Select(UnitySessionId.Selector(actor.Root.transform)));
        }

        [Test]
        public void PreviewSceneDoesNotExposeAnAncestor()
        {
            var scene=EditorSceneManager.NewPreviewScene();
            try
            {
                SceneManager.MoveGameObjectToScene(actor.Root,scene);
                Assert.IsNull(UnityModelAgent.Run(face,Analyze)["rootHint"]);
                Assert.Throws<ArgumentException>(()=>Select(UnitySessionId.Selector(actor.Root.transform)));
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }
    }
}
