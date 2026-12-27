using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEngine;

namespace SceneReplay.Unity.Tests
{
    public class CharacterStudyTests
    {
        [TestCase("uniform", .94f)]
        [TestCase("track", 1f)]
        public void ReferenceFitKeepsContactsAndProducesWorkingExpressions(string name, float build)
        {
            var goal = name=="uniform" ? new[]{.22952f,.20706f,.17897f,.19009f} :
                new[]{.22934f,.20529f,.17521f,.17379f};
            var look = UnityCharacterBuilder.FitOutfit(CharacterDesign.Preset(name),name,build,
                goal,out float before,out float after);
            Assert.Less(after,before);
            var opts = new JObject { ["preset"]=name, ["build"]=build, ["controls"]=JObject.Parse(look.Export()) };
            var go = UnityCharacterBuilder.Create(opts);
            var baked = new Mesh();
            try
            {
                var avatar = go.GetComponent<Animator>().avatar;
                Assert.True(avatar.isHuman && avatar.isValid);
                Assert.True((bool)UnityCharacterSkin.Analyze(go,false)["valid"]);
                var parts = go.GetComponentsInChildren<SkinnedMeshRenderer>();
                var bounds = new Bounds(Vector3.zero,Vector3.zero);
                foreach (var r in parts)
                {
                    Assert.AreEqual("SceneReplay/Character study",r.sharedMaterial.shader.name);
                    r.BakeMesh(baked);
                    foreach (var p in baked.vertices) bounds.Encapsulate(p);
                }
                Assert.AreEqual(1.76f,bounds.size.y,.003f);
                var face = parts.Single(r=>r.name=="Face");
                Assert.AreEqual(3,face.sharedMesh.blendShapeCount);
                foreach (var key in new[]{"Blink","Smile","JawOpen"})
                {
                    face.BakeMesh(baked);
                    var prior = baked.vertices;
                    int shape = face.sharedMesh.GetBlendShapeIndex(key);
                    Assert.GreaterOrEqual(shape,0);
                    face.SetBlendShapeWeight(shape,100);
                    face.BakeMesh(baked);
                    Assert.Greater(prior.Zip(baked.vertices,Vector3.Distance).Max(),.001f);
                    face.SetBlendShapeWeight(shape,0);
                }
                go.GetComponentsInChildren<Transform>().Single(t=>t.name=="LeftUpperArm").localRotation =
                    Quaternion.Euler(0,10,60);
                foreach (var part in parts)
                {
                    part.BakeMesh(baked);
                    Assert.IsTrue(baked.vertices.All(p=>float.IsFinite(p.sqrMagnitude) && p.sqrMagnitude<6));
                }
            }
            finally
            {
                Object.DestroyImmediate(baked);
                UnityCharacterBuilder.Dispose(go);
            }
        }

        [Test]
        public void ReviewCanRunViaCharacterAgent()
        {
            var result = UnityModelAgent.Run(null,"{'mode':'character','action':'design','options':"+
                "{'preset':'track','controls':{'body':{'thigh':0.4}}},'review':true}");
            Assert.True((bool)result["accepted"]);
            Assert.False((bool)result["applied"]);
            Assert.IsNotEmpty((string)result["review"]["imageBase64"]);
        }
    }
}
