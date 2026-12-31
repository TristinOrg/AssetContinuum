using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class CharacterPigmentTests
    {
        private GameObject root;
        private MeshFilter slot;
        private Mesh original;
        private Color32[] colors;

        [SetUp]
        public void Start()
        {
            root=GameObject.CreatePrimitive(PrimitiveType.Cube);
            slot=root.GetComponent<MeshFilter>();
            original=Object.Instantiate(slot.sharedMesh);
            slot.sharedMesh=original;
            colors=Enumerable.Range(0,original.vertexCount).Select(i=>
                new Color32(48,69,(byte)(i<8 ? 19 : 20),(byte)(i*7))).ToArray();
            original.colors32=colors;
        }

        [TearDown]
        public void End()
        {
            Object.DestroyImmediate(root);
            Object.DestroyImmediate(original);
        }

        private JObject Run(JObject op)=>UnityCharacterAgent.Run(root,op);
        private JObject Palette()=>Run(JObject.Parse("{'mode':'character','action':'palette','renderer':'.'}"));
        private JObject Preview()
        {
            var request=JObject.Parse("{'mode':'character','action':'preview','edits':[{'kind':'vertexTint',"+
                "'renderer':'.','from':'#304513','to':'#ABCDEF','expectedCount':8}]}");
            request["edits"][0]["revision"]=Palette()["revision"];
            return request;
        }
        private JObject Apply(JObject trial)=>Run(new JObject { ["mode"]="character",
            ["action"]="apply",["ticket"]=trial["ticket"] });

        [Test]
        public void AppliedIntentRepreviewsOnRebuiltInstanceButCannotAuthorizeIt()
        {
            var request=Preview();
            var trial=Run(request);
            Assert.AreEqual("sceneInstance",(string)trial["meshReplacement"]["scope"]);
            Assert.IsTrue((bool)trial["meshReplacement"]["checkCachedReferences"]);
            var result=Apply(trial);
            var intent=(JObject)result["intent"];
            Assert.IsTrue(JToken.DeepEquals(request,intent));
            Assert.IsNull(intent["ticket"]);
            var rebuilt=GameObject.CreatePrimitive(PrimitiveType.Cube);
            var fresh=Object.Instantiate(original);
            var filter=rebuilt.GetComponent<MeshFilter>();
            filter.sharedMesh=fresh;
            try
            {
                var next=UnityCharacterAgent.Run(rebuilt,intent);
                Assert.AreNotEqual((string)trial["ticket"],(string)next["ticket"]);
                Assert.AreSame(fresh,filter.sharedMesh);
                var points=fresh.vertices;
                points[0]+=Vector3.up;
                fresh.vertices=points;
                Assert.Throws<InvalidOperationException>(()=>UnityCharacterAgent.Run(rebuilt,intent));
                Assert.AreSame(fresh,filter.sharedMesh);
            }
            finally
            {
                Undo.PerformUndo();
                Object.DestroyImmediate(rebuilt);
                Object.DestroyImmediate(fresh);
            }
        }

        [Test]
        public void CopiesJustTheSelectedMeshAndReplaysFinishedColors()
        {
            var peer=Object.Instantiate(root);
            try
            {
                Assert.AreEqual(2,(int)Palette()["distinct"]);
                var trial=Run(Preview());
                Assert.AreSame(original,slot.sharedMesh);
                Assert.AreEqual(0,(int)trial["verification"]["movedVertices"]);
                var result=Apply(trial);
                Assert.AreEqual(8,(int)result["changes"][0]["changedVertices"]);
                Assert.AreSame(original,peer.GetComponent<MeshFilter>().sharedMesh);
                CollectionAssert.AreEqual(colors,original.colors32);
                var expected=colors.Select((c,i)=>i<8 ? new Color32(171,205,239,c.a) : c).ToArray();
                CollectionAssert.AreEqual(expected,slot.sharedMesh.colors32);
                Undo.PerformUndo();
                Assert.AreSame(original,slot.sharedMesh);
                Undo.PerformRedo();
                CollectionAssert.AreEqual(expected,slot.sharedMesh.colors32);
                Undo.PerformUndo();
                Assert.AreSame(original,slot.sharedMesh);
            }
            finally { Object.DestroyImmediate(peer); }
        }

        [Test]
        public void BoxScopesBothPaletteAndTintInMeshCoordinates()
        {
            root.transform.localScale=new Vector3(-2,1,1);
            original.colors32=colors=colors.Select(c=>new Color32(48,69,19,c.a)).ToArray();
            var query=JObject.Parse("{'mode':'character','action':'palette','renderer':'.',"+
                "'box':{'min':[0,-1,-1],'max':[0.5,1,1]}}");
            var read=Run(query);
            Assert.AreEqual(24,(int)read["vertices"]);
            Assert.AreEqual(12,(int)read["selectedVertices"]);
            Assert.AreEqual(12,(int)read["colors"][0]["count"]);
            Assert.AreEqual(.5f,(float)read["colors"][0]["min"][0]);
            Assert.AreEqual(.5f,(float)read["colors"][0]["max"][0]);
            var request=Preview();
            var edit=request["edits"][0];
            edit["expectedCount"]=12;
            edit["revision"]=read["revision"];
            edit["box"]=JObject.Parse("{'min':[-0.5,-1,-1],'max':[0,1,1]}");
            Assert.Throws<InvalidOperationException>(()=>Run(request),"equal counts on the other side");
            edit["box"]=query["box"];
            var trial=Run(request);
            Assert.AreSame(original,slot.sharedMesh);
            Apply(trial);
            var expected=original.vertices.Select((p,i)=>p.x>0 ? new Color32(171,205,239,colors[i].a) : colors[i]).ToArray();
            CollectionAssert.AreEqual(expected,slot.sharedMesh.colors32);
            CollectionAssert.AreEqual(colors,original.colors32);
            Undo.PerformUndo();
            Assert.AreSame(original,slot.sharedMesh);
            Undo.PerformRedo();
            CollectionAssert.AreEqual(expected,slot.sharedMesh.colors32);
            Undo.PerformUndo();
        }

        [TestCase("{'min':[1,0,0],'max':[0,1,1]}")]
        [TestCase("{'min':[0,0,0]}")]
        [TestCase("{'min':[0,0,0],'max':[1,1,1],'axis':'x'}")]
        [TestCase("null")]
        public void InvalidPaletteBoxCannotFallBackToTheWholeMesh(string box)
        {
            var request=Preview();
            request["edits"][0]["box"]=JToken.Parse(box);
            Assert.Throws<ArgumentException>(()=>Run(request));
            Assert.AreSame(original,slot.sharedMesh);
        }

        [Test]
        public void RejectsStaleContentEvenWithIdenticalColorCountsAndConsumesFailedTicket()
        {
            var request=Preview();
            var trial=Run(request);
            (colors[0],colors[9])=(colors[9],colors[0]);
            original.colors32=colors;
            Assert.Throws<InvalidOperationException>(()=>Apply(trial));
            Assert.Throws<InvalidOperationException>(()=>Apply(trial));
            Assert.Throws<InvalidOperationException>(()=>Run(request));
            Assert.AreSame(original,slot.sharedMesh);
            CollectionAssert.AreEqual(colors,original.colors32);
        }

        [Test]
        public void VisualFailureRestoresTheSourceAndIssuesNoTicket()
        {
            if (SystemInfo.graphicsDeviceType==UnityEngine.Rendering.GraphicsDeviceType.Null) Assert.Ignore("Requires graphics.");
            var material=new Material(Shader.Find("SceneReplay/Character study"));
            try
            {
                root.GetComponent<Renderer>().sharedMaterial=material;
                material.SetFloat("_Detail",1);
                var request=Preview();
                var edit=(JObject)request["edits"][0];
                edit["expectedCount"]=original.vertexCount;
                original.colors32=Enumerable.Repeat(colors[0],original.vertexCount).ToArray();
                edit["revision"]=Palette()["revision"];
                edit["frontAxis"]="+x";
                edit["viewLimits"]=JObject.Parse("{'front':{}}");
                var denied=Run(request);
                Assert.IsFalse((bool)denied["ready"]);
                Assert.IsNull(denied["ticket"]);
                Assert.Greater((int)denied["patchReview"]["metrics"][0]["outside"],0);
                Assert.AreSame(original,slot.sharedMesh);
                edit["viewLimits"]=JObject.Parse("{'front':{'rect':[0,0,512,512],'minChanged':10}}");
                var allowed=Run(request);
                Assert.IsTrue((bool)allowed["patchReview"]["passed"]);
                Assert.IsNotNull(allowed["ticket"]);
                Assert.AreSame(original,slot.sharedMesh);
                // A late application veto after geometry and image checks must revert the copy too.
                var trial=UnityCharacterAgent.Run(root,request,(_,report)=>
                {
                    if ((string)report["action"]=="apply" && report["patchReview"]!=null)
                        throw new InvalidOperationException("late veto");
                });
                StringAssert.Contains("late veto",Assert.Throws<InvalidOperationException>(()=>Apply(trial)).Message);
                Assert.AreSame(original,slot.sharedMesh);
                Assert.Throws<InvalidOperationException>(()=>Apply(trial));
            }
            finally { Object.DestroyImmediate(material); }
        }

        [Test]
        public void RejectsUnreviewedOrLossyReplacements()
        {
            var request=Preview();
            request["edits"][0]["expectedCount"]=7;
            Assert.Throws<ArgumentException>(()=>Run(request));
            request["action"]="edit";
            request["edits"][0]["expectedCount"]=8;
            Assert.Throws<ArgumentException>(()=>Run(request));
            original.colors=colors.Select(c=>(Color)c).ToArray();
            Assert.Throws<ArgumentException>(()=>Palette());
            Assert.AreSame(original,slot.sharedMesh);
        }
    }
}
