using System;
using System.Reflection;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class PrefabBindingsTests
    {
        private SkinnedSample source;
        private GameObject copy;
        private Action<GameObject,GameObject> verify;

        [SetUp]
        public void SetUp()
        {
            var type=typeof(UnityCharacterAssets).Assembly.GetType("SceneReplay.Unity.Editor.UnityPrefabBindings",true);
            verify=(Action<GameObject,GameObject>)type.GetMethod("Verify",BindingFlags.NonPublic|BindingFlags.Static)
                .CreateDelegate(typeof(Action<GameObject,GameObject>));
            source=new SkinnedSample();
            source.Head.SetParent(source.Root.transform);
            source.Head.name=source.Hips.name;
            source.Skin.SetBlendShapeWeight(0,37);
        }

        [TearDown]
        public void TearDown()
        {
            if (copy) Object.DestroyImmediate(copy);
            source?.Dispose();
        }

        private SkinnedMeshRenderer Duplicate()
        {
            copy=Object.Instantiate(source.Root);
            verify(source.Root,copy);
            return copy.GetComponent<SkinnedMeshRenderer>();
        }

        private void Reject(string field)
        {
            var error=Assert.Throws<InvalidOperationException>(()=>verify(source.Root,copy));
            StringAssert.Contains(field,error.Message);
        }

        [TestCase("bone 0")]
        [TestCase("root bone")]
        [TestCase("blend shape")]
        [TestCase("skinned mesh")]
        public void AnotherValidSkinDoesNotProveTheOriginalBindingsSurvived(string field)
        {
            var skin=Duplicate();
            Mesh other=null;
            try
            {
                var bones=skin.bones;
                Assert.AreEqual(bones[0].name,bones[1].name);
                if (field=="bone 0") skin.bones=new[]{bones[1],bones[0]};
                else if (field=="root bone") skin.rootBone=bones[1];
                else if (field=="blend shape") skin.SetBlendShapeWeight(0,38);
                else skin.sharedMesh=other=Object.Instantiate(source.Mesh);
                Assert.IsTrue((bool)UnityCharacterSkin.Analyze(copy,false)["valid"]);
                Reject(field);
            }
            finally { if (other) Object.DestroyImmediate(other); }
        }

        [Test]
        public void UnstyledMaterialSlotsCompareReferencesEvenWhenNamesMatch()
        {
            var first=new Material(Shader.Find("Standard")) { name="Cloth" };
            var second=new Material(first) { name=first.name };
            try
            {
                source.Skin.sharedMaterials=new[]{first,second};
                var skin=Duplicate();
                skin.sharedMaterials=new[]{second,first};
                Reject("material slots");
            }
            finally
            {
                Object.DestroyImmediate(first);
                Object.DestroyImmediate(second);
            }
        }

        [TestCase("filter mesh")]
        [TestCase("collider mesh")]
        [TestCase("probe anchor")]
        [TestCase("LOD")]
        public void InactiveChildReferencesUseTheSameSiblingPath(string field)
        {
            source.Head.gameObject.SetActive(false);
            source.Head.gameObject.AddComponent<MeshFilter>().sharedMesh=source.Mesh;
            source.Head.gameObject.AddComponent<MeshCollider>().sharedMesh=source.Mesh;
            var renderer=source.Head.gameObject.AddComponent<MeshRenderer>();
            renderer.probeAnchor=source.Hips;
            source.Root.AddComponent<LODGroup>().SetLODs(new[]{new LOD(.2f,new Renderer[]{renderer})});
            var skin=Duplicate();
            var head=copy.transform.GetChild(1);
            Mesh other=null;
            try
            {
                if (field=="filter mesh") head.GetComponent<MeshFilter>().sharedMesh=null;
                else if (field=="collider mesh")
                {
                    // Clearing a collider can fall back to the colocated MeshFilter in the Editor.
                    var collider=head.GetComponent<MeshCollider>();
                    collider.sharedMesh=other=Object.Instantiate(source.Mesh);
                    Assert.AreSame(other,collider.sharedMesh);
                }
                else if (field=="probe anchor") head.GetComponent<MeshRenderer>().probeAnchor=head;
                else copy.GetComponent<LODGroup>().SetLODs(new[]{new LOD(.2f,new Renderer[]{skin})});
                Reject(field);
            }
            finally { if (other) Object.DestroyImmediate(other); }
        }

        [TestCase("Animator enabled")]
        [TestCase("Animator playback mode")]
        [TestCase("root motion")]
        [TestCase("active state")]
        [TestCase("layer")]
        [TestCase("renderer shadows")]
        [TestCase("renderer visibility")]
        [TestCase("collider state")]
        public void VerifyRejectsRuntimeStateLostInARegularVariant(string field)
        {
            source.Root.AddComponent<Animator>();
            source.Head.gameObject.AddComponent<BoxCollider>();
            var skin=Duplicate();
            var animator=copy.GetComponent<Animator>();
            var head=copy.transform.GetChild(1).gameObject;
            switch (field)
            {
                case "Animator enabled": animator.enabled=false; break;
                case "Animator playback mode": animator.updateMode=AnimatorUpdateMode.UnscaledTime; break;
                case "root motion": animator.applyRootMotion=!animator.applyRootMotion; break;
                case "active state": head.SetActive(false); break;
                case "layer": head.layer=2; break;
                case "renderer shadows": skin.receiveShadows=!skin.receiveShadows; break;
                case "renderer visibility": skin.enabled=false; break;
                case "collider state": head.GetComponent<BoxCollider>().enabled=false; break;
            }
            Reject(field);
        }

        [Test]
        public void ChecksControllerOnTheCorrectChild()
        {
            string path=AssetDatabase.GenerateUniqueAssetPath("Assets/Bindings.controller");
            var controller=UnityEditor.Animations.AnimatorController.CreateAnimatorControllerAtPath(path);
            try
            {
                source.Head.gameObject.AddComponent<Animator>().runtimeAnimatorController=controller;
                Duplicate();
                copy.GetComponentInChildren<Animator>().runtimeAnimatorController=null;
                Reject("controller");
            }
            finally { AssetDatabase.DeleteAsset(path); }
        }

        [Test]
        public void LegacySecondaryClipsAreIncluded()
        {
            var first=new AnimationClip { name="Idle",legacy=true };
            var second=new AnimationClip { name="Walk",legacy=true };
            try
            {
                var animation=source.Root.AddComponent<Animation>();
                AnimationUtility.SetAnimationClips(animation,new[]{first,second});
                animation.clip=first;
                Duplicate();
                AnimationUtility.SetAnimationClips(copy.GetComponent<Animation>(),new[]{first});
                Reject("animation clips");
            }
            finally
            {
                Object.DestroyImmediate(first);
                Object.DestroyImmediate(second);
            }
        }
    }
}
