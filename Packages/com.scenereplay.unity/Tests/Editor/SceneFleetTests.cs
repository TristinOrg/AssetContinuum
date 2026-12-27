using System;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEngine;
using UnityEditor;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class SceneFleetTests
    {
        private GameObject root;
        private Transform a,b,c;
        [SetUp]
        public void Begin()
        {
            root=new GameObject("Warehouse");
            Transform Box(string name,float scale)
            {
                var t=GameObject.CreatePrimitive(PrimitiveType.Cube).transform;
                t.SetParent(root.transform,false);
                t.name=name;
                t.localScale=Vector3.one*scale;
                return t;
            }
            a=Box("Case1",1);
            b=Box("Case2",2);
            c=Box("Bin",1);
        }
        [TearDown] public void End()=>Object.DestroyImmediate(root);

        [Test]
        public void PagesBoundedSelectionAndRejectsChangedRevision()
        {
            for (int i=0;i<5000;i++) new GameObject("Shelf").transform.SetParent(root.transform,false);
            var query=JObject.Parse("{'action':'inventory','name':'shelf','limit':12}");
            var first=UnitySceneFleet.Run(root,query);
            Assert.AreEqual(5000,(int)first["matched"]);
            Assert.AreEqual(12,((JArray)first["rows"]).Count);
            query["revision"]=first["revision"];
            query["offset"]=first["next"];
            var second=UnitySceneFleet.Run(root,query);
            Assert.AreNotEqual((string)first["rows"][0]["id"],(string)second["rows"][0]["id"]);
            root.transform.GetChild(4).name="Renamed";
            Assert.Throws<InvalidOperationException>(()=>UnitySceneFleet.Run(root,query));
        }

        private JObject Layout()
        {
            var ids=new JArray();
            foreach (var part in new[]{a,b,c}) ids.Add(UnitySessionId.Selector(part));
            return new JObject { ["action"]="layout",["axis"]="x",["gap"]=0.25,["ids"]=ids };
        }

        [Test]
        public void InvalidBookmarkCannotTurnNameHintsIntoAnEdit()
        {
            var stamp=UnitySelectionStamp.Capture(root);
            Assert.Throws<ArgumentException>(()=>UnityModelAgent.Run(root,
                "{'mode':'scene','action':'bookmark','nodeId':''}"));
            Assert.Throws<ArgumentException>(()=>UnityModelAgent.Run(root,
                "{'mode':'scene','action':'resolve','bookmark':{'version':2,'name':'Case1'}}"));
            Assert.AreEqual(stamp,UnitySelectionStamp.Capture(root));
        }

        [Test]
        public void UsesWorldBoundsOfUnequalAssetsWithSingleUndo()
        {
            var plan=UnitySceneFleet.Run(root,Layout());
            Assert.AreEqual(Vector3.zero,b.position);
            Assert.AreEqual(2,UnityEditPreview.Apply(root,(string)plan["ticket"]));
            Assert.AreEqual(1.75f,b.position.x,1e-5f);
            Assert.AreEqual(3.5f,c.position.x,1e-5f);
            Undo.PerformUndo();
            Assert.AreEqual(Vector3.zero,c.position);
            Assert.AreEqual(Vector3.zero,b.position);
        }

        [Test]
        public void AlignsBottomAndBackToFirstBoxWithOneUndo()
        {
            var before=new Vector3(-1,2,3);
            c.position=before;
            var request=Layout();
            request["align"]=JObject.Parse("{'y':'min','z':'max'}");
            var plan=UnitySceneFleet.Run(root,request);
            var expected=new Vector3(1.75f,0.5f,-0.5f);
            CollectionAssert.AreEqual(new[]{expected.x,expected.y,expected.z},
                plan["changes"][0]["to"].ToObject<float[]>());
            Assert.AreEqual(Vector3.zero,b.position);
            Assert.AreEqual(before,c.position);
            Assert.AreEqual(2,UnityEditPreview.Apply(root,(string)plan["ticket"]));
            Assert.AreEqual(Vector3.zero,a.position);
            Assert.AreEqual(expected,b.position);
            Assert.AreEqual(new Vector3(3.5f,0,0),c.position);
            Undo.PerformUndo();
            Assert.AreEqual(Vector3.zero,b.position);
            Assert.AreEqual(before,c.position);
        }

        [Test]
        public void AlignsOffsetGroupByWorldCenterUnderRotatedParentAndKeepsOtherAxis()
        {
            root.transform.rotation=Quaternion.Euler(12,35,0);
            root.transform.localScale=new Vector3(1.5f,2,1);
            var group=new GameObject("Group").transform;
            group.SetParent(root.transform,false);
            b.SetParent(group,false);
            b.localPosition=new Vector3(2,3,-1);
            var before=b.GetComponent<Renderer>().bounds;
            var first=a.GetComponent<Renderer>().bounds;
            var request=Layout();
            request["ids"]=new JArray(UnitySessionId.Selector(a),UnitySessionId.Selector(group));
            request["axis"]="z";
            request["align"]=JObject.Parse("{'x':'center'}");
            var plan=UnitySceneFleet.Run(root,request);
            Assert.AreEqual(1,UnityEditPreview.Apply(root,(string)plan["ticket"]));
            var after=b.GetComponent<Renderer>().bounds;
            Assert.AreEqual(first.center.x,after.center.x,1e-4f);
            Assert.AreEqual(first.max.z+0.25f,after.min.z,1e-4f);
            Assert.AreEqual(before.center.y,after.center.y,1e-4f);
            Assert.AreEqual(new Vector3(2,3,-1),b.localPosition);
            Assert.AreEqual(Vector3.zero,c.position);
            Undo.PerformUndo();
            Assert.AreEqual(Vector3.zero,group.localPosition);
        }

        [TestCase("{'x':'min'}")]
        [TestCase("{'q':'max'}")]
        [TestCase("{'y':'min','z':'middle'}")]
        [TestCase("{'y':3}")]
        [TestCase("[]")]
        [TestCase("{}")]
        [TestCase("null")]
        public void RejectsInvalidAlignmentAndClearsEarlierPreview(string value)
        {
            var request=Layout();
            var ticket=(string)UnitySceneFleet.Run(root,request)["ticket"];
            request["align"]=JToken.Parse(value);
            var error=Assert.Throws<ArgumentException>(()=>UnitySceneFleet.Run(root,request));
            StringAssert.Contains("shape.scene.align",error.Message);
            Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,ticket));
            Assert.AreEqual(Vector3.zero,b.position);
        }

        [Test]
        public void TravelLimitIncludesBothAlignmentOffsets()
        {
            var request=Layout();
            request["ids"][2].Remove();
            request["align"]=JObject.Parse("{'y':'min','z':'max'}");
            // Axial travel is 1.75 and either transverse correction alone gives 1.82. Together they give 1.89.
            request["maxDistance"]=1.85;
            var error=Assert.Throws<ArgumentException>(()=>UnitySceneFleet.Run(root,request));
            StringAssert.Contains("shape.scene.travel",error.Message);
            request["maxDistance"]=1.9;
            var ticket=(string)UnitySceneFleet.Run(root,request)["ticket"];
            a.position=Vector3.up;
            Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,ticket));
            Assert.AreEqual(Vector3.zero,b.position);
        }

        [Test]
        public void FixedWorldBoundsFailAlignmentAndRollBackEarlierMoves()
        {
            // The last renderer stays at its requested X gap but cannot follow the transform in Y.
            c.position=new Vector3(3.5f,2,0);
            c.GetComponent<Renderer>().bounds=new Bounds(c.position,Vector3.one);
            var request=Layout();
            request["align"]=JObject.Parse("{'y':'min'}");
            var plan=UnitySceneFleet.Run(root,request);
            var error=Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,(string)plan["ticket"]));
            StringAssert.Contains("shape.scene.align",error.Message);
            Assert.AreEqual(Vector3.zero,b.position);
            Assert.AreEqual(new Vector3(3.5f,2,0),c.position);
        }

        [Test]
        public void RejectsInactiveSkinReferencingASiblingBone()
        {
            var go=new GameObject("Outfit");
            go.transform.SetParent(root.transform);
            go.SetActive(false);
            go.AddComponent<SkinnedMeshRenderer>().bones=new[]{b};
            Assert.Throws<ArgumentException>(()=>UnitySceneFleet.Run(root,Layout()));
        }

        [Test]
        public void RefusesPartialWriteWhenLastTargetWasEdited()
        {
            var ticket=UnitySceneFleet.Run(root,Layout())["ticket"];
            c.localScale*=2;
            Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,(string)ticket));
            Assert.AreEqual(Vector3.zero,b.position);
            var invalid=Layout();
            invalid["ids"][1]=invalid["ids"][0];
            Assert.Throws<ArgumentException>(()=>UnitySceneFleet.Run(root,invalid));
        }
    }
}
