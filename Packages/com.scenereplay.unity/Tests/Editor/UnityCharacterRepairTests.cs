using System;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class UnityCharacterRepairTests
    {
        private GameObject root;
        private Transform tuft,head;
        private Mesh mesh;
        private Object[] previous;

        [SetUp]
        public void SetUp()
        {
            previous=Selection.objects;
            root=new GameObject("Rig");
            Selection.activeGameObject=root;
            Transform Child(Transform parent,string label)
            {
                var t=new GameObject(label).transform;
                t.SetParent(parent,false);
                return t;
            }
            head=Child(Child(root.transform,"Neck"),"Head");
            head.localPosition=Vector3.up*.1f;
            tuft=Child(head,"Secondary");
            var skin=Child(root.transform,"Piece").gameObject.AddComponent<SkinnedMeshRenderer>();
            // One exclusively weighted branch with a well-resolved silhouette in all views.
            mesh=new Mesh
            {
                vertices=Enumerable.Range(0,8).Select(i=>new Vector3(
                    (i&1)==0 ? -.06f : .06f,(i&2)==0 ? .04f : .16f,(i&4)==0 ? -.06f : .06f)).ToArray(),
                triangles=new[]{0,1,3,0,3,2,4,6,7,4,7,5,0,2,6,0,6,4,1,5,7,1,7,3,0,4,5,0,5,1,2,3,7,2,7,6},
                bindposes=new[]{tuft.worldToLocalMatrix},
                boneWeights=Enumerable.Repeat(new BoneWeight { weight0=1 },8).ToArray()
            };
            skin.rootBone=head;
            skin.bones=new[]{tuft};
            skin.sharedMesh=mesh;
        }

        [TearDown]
        public void TearDown()
        {
            Selection.objects=previous;
            Object.DestroyImmediate(root);
            Object.DestroyImmediate(mesh);
        }

        private JObject Run(JObject request)=>UnityModelAgent.Run(root,request.ToString());

        private JObject Request(Vector3 offset)
        {
            tuft.localPosition=offset;
            try
            {
                var capture=Run(new JObject { ["mode"]="vision",["action"]="capture" });
                return new JObject { ["mode"]="character",["action"]="repair",["reference"]=capture["reference"] };
            }
            finally { tuft.localPosition=Vector3.zero; }
        }

        private static JArray Shift(float x,float y=0)=>new(new JObject { ["kind"]="hairOffset",
            ["renderer"]="Piece",["chain"]="Secondary",["x"]=x,["y"]=y,["z"]=0 });

        private JObject Apply(JToken ticket)=>Run(new JObject { ["mode"]="character",["action"]="apply",["ticket"]=ticket });

        [Test]
        public void FocusRequiresAnUnambiguousVisibleSkinAndNeverMovesOtherControls()
        {
            var request=Request(Vector3.right*.02f);
            request["focus"]="Piece";
            request["candidates"]=new JArray { Shift(.02f) };
            var other=GameObject.CreatePrimitive(PrimitiveType.Cube);
            other.transform.SetParent(root.transform,false);
            other.transform.localScale=Vector3.one*2;
            var result=Run(request);
            Assert.IsTrue((bool)result["ready"]);
            Assert.AreEqual(1,(float)result["after"]["score"],1e-6f);
            request["focus"]="Other";
            Assert.Throws<ArgumentException>(()=>Run(request));
            request["focus"]="Piece";
            request["candidates"][0][0]["kind"]="neckLift";
            Assert.Throws<ArgumentException>(()=>Run(request));
            Assert.AreEqual(Vector3.zero,tuft.localPosition);
        }

        [Test]
        public void RanksOnlySafeTrialsAndRechecksOneUndoableWinner()
        {
            var request=Request(Vector3.right*.02f);
            request["review"]=true;
            request["maxDisplacement"]=.021;
            request["candidates"]=new JArray(Shift(.01f),Shift(.025f),Shift(.02f,.005f),Shift(.02f));
            var result=Run(request);
            Assert.IsTrue((bool)result["ready"]);
            Assert.IsFalse((bool)result["applied"]);
            Assert.AreEqual(3,(int)result["selected"]);
            StringAssert.Contains("displacement",(string)result["trials"][1]["reason"]);
            Assert.AreEqual("viewRegression",(string)result["trials"][2]["reason"]);
            Assert.AreEqual(1,(float)result["after"]["score"],1e-6f);
            Assert.IsNotEmpty((string)result["review"]["diffBase64"]);
            Assert.AreEqual(Vector3.zero,tuft.localPosition);
            result["edits"][0]["x"]=-.02;
            var applied=Apply(result["ticket"]);
            Assert.AreEqual(1,(float)applied["repair"]["score"],1e-6f);
            Assert.AreEqual(.02f,tuft.localPosition.x,1e-6f);
            Assert.Throws<InvalidOperationException>(()=>Apply(result["ticket"]));
            Undo.PerformUndo();
            Assert.AreEqual(Vector3.zero,tuft.localPosition);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ProposesBoundedCorrectionsOnTheRequestedBindingOnly(bool neck)
        {
            root.transform.rotation=Quaternion.Euler(0,90,0);
            var request=Request((neck ? Vector3.up : Vector3.right)*.02f);
            request["probe"]=neck ? new JObject { ["kind"]="neckLift",["meters"]=.02f } :
                new JObject { ["kind"]="hairOffset",["renderer"]="Piece",["chain"]="Secondary",["meters"]=.02f };
            var result=Run(request);
            Assert.IsTrue((bool)result["ready"]);
            Assert.AreEqual(1,(float)result["after"]["score"],1e-6f);
            Assert.LessOrEqual((float)result["verification"]["maxDisplacement"],.02001f);
            Assert.AreEqual(Vector3.zero,tuft.localPosition);
            Assert.AreEqual(.1f,head.localPosition.y,1e-6f);
            Apply(result["ticket"]);
            Assert.AreEqual(neck,head.localPosition.y>.11f);
            Assert.AreEqual(!neck,tuft.localPosition.x>.01f);
            Undo.PerformUndo();
        }

        [Test]
        public void NoImprovementOrConflictingCamerasInvalidatePreviousTicket()
        {
            var request=Request(Vector3.right*.02f);
            request["candidates"]=new JArray(Shift(.02f),Shift(-.02f));
            var previousTicket=Run(request)["ticket"];
            Assert.IsNotNull(previousTicket);
            request["minGain"]=1;
            Assert.IsNull(Run(request)["ticket"]);
            Assert.Throws<InvalidOperationException>(()=>Apply(previousTicket));
            request.Remove("minGain");
            root.transform.localScale=new Vector3(.5f,1,1);
            var narrow=Request(Vector3.zero);
            root.transform.localScale=Vector3.one;
            request["reference"]["views"]["top"]=narrow["reference"]["views"]["top"];
            var result=Run(request);
            Assert.IsFalse((bool)result["ready"]);
            Assert.IsNull(result["ticket"]);
            StringAssert.Contains("calibration",(string)result["reason"]);
            Assert.AreEqual(Vector3.zero,tuft.localPosition);
        }

        [Test]
        public void DivergentReplayRollsBackTheWriteAndConsumesTheTicket()
        {
            var request=Request(Vector3.right*.02f);
            request["candidates"]=new JArray { Shift(.02f) };
            var ticket=Run(request)["ticket"];
            Assert.IsNotNull(ticket);
            // Simulate an edit provider reproducing a legal but different displacement.
            // Keep the selection unchanged so the original stale check cannot hide a missing post-check.
            var field=typeof(UnityCharacterAgent).GetField("pending",BindingFlags.Static|BindingFlags.NonPublic);
            var payload=(JObject)field.GetValue(null);
            payload["edits"][0]["x"]=.01f;
            var failure=Assert.Throws<InvalidOperationException>(()=>Apply(ticket));
            StringAssert.Contains("repair.verify",failure.Message);
            Assert.AreEqual(Vector3.zero,tuft.localPosition);
            Assert.Throws<InvalidOperationException>(()=>Apply(ticket));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void InvisibleBranchesCannotIssueOrRedeemATicket(bool forceOff)
        {
            var request=Request(Vector3.right*.02f);
            request["candidates"]=new JArray { Shift(.02f) };
            var ticket=Run(request)["ticket"];
            Assert.IsNotNull(ticket);
            var skin=root.GetComponentInChildren<SkinnedMeshRenderer>();
            if (forceOff) skin.forceRenderingOff=true;
            else skin.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;
            Assert.Throws<InvalidOperationException>(()=>Apply(ticket));
            Assert.Throws<InvalidOperationException>(()=>Apply(ticket));
            var empty=Run(request);
            Assert.AreEqual("noVisibleSurfaces",(string)empty["reason"]);
            Assert.IsNull(empty["ticket"]);
            StringAssert.Contains("shape.review.empty",Assert.Throws<ArgumentException>(()=>Request(Vector3.zero)).Message);

            // A visible neighbour must not make the hidden branch eligible for a combined proposal.
            root.AddComponent<MeshFilter>().sharedMesh=mesh;
            root.AddComponent<MeshRenderer>();
            var result=Run(request);
            Assert.IsFalse((bool)result["ready"]);
            Assert.IsNull(result["ticket"]);
            StringAssert.Contains("shape.character.hidden",(string)result["trials"][0]["reason"]);
            Assert.AreEqual(Vector3.zero,tuft.localPosition);
        }

        [Test]
        public void RejectsUnresolvedLodsAndVisibleVertexOverrides()
        {
            var request=Request(Vector3.right*.02f);
            request["candidates"]=new JArray { Shift(.02f) };
            root.AddComponent<MeshFilter>().sharedMesh=mesh;
            var extra=root.AddComponent<MeshRenderer>();
            var group=root.AddComponent<LODGroup>();
            group.SetLODs(new[]{new LOD(.5f,new Renderer[]{root.GetComponentInChildren<SkinnedMeshRenderer>()}),
                new LOD(.1f,new Renderer[]{extra})});
            var lod=Run(request);
            Assert.AreEqual("unresolvedLOD",(string)lod["reason"]);
            Assert.IsNull(lod["ticket"]);
            group.enabled=false;
            var stream=new Mesh { vertices=mesh.vertices };
            try
            {
                extra.additionalVertexStreams=stream;
                var result=Run(request);
                Assert.AreEqual("additionalVertexStreams",(string)result["reason"]);
                Assert.IsNull(result["ticket"]);
                extra.forceRenderingOff=true;
                Assert.IsTrue((bool)Run(request)["ready"]);
            }
            finally
            {
                extra.additionalVertexStreams=null;
                Object.DestroyImmediate(stream);
            }
        }

        [Test]
        public void RejectsUnboundedSearchAndUnsupportedSideEffects()
        {
            var request=Request(Vector3.right*.02f);
            request["probe"]=new JObject { ["kind"]="hairOffset",["meters"]=.08f,["renderer"]="Piece",["chain"]="Secondary" };
            Assert.Throws<ArgumentException>(()=>Run(request));
            request.Remove("probe");
            request["candidates"]=new JArray(Enumerable.Range(0,9).Select(_=>Shift(.01f)));
            Assert.Throws<ArgumentException>(()=>Run(request));
            var edits=Shift(.01f);
            edits.Add(new JObject { ["kind"]="tint" });
            request["candidates"]=new JArray { edits };
            Assert.Throws<ArgumentException>(()=>Run(request));
            Assert.AreEqual(Vector3.zero,tuft.localPosition);
        }
    }
}
