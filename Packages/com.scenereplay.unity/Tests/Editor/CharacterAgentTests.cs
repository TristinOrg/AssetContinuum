using System;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class CharacterAgentTests
    {
        private GameObject root;
        private SkinnedMeshRenderer skin;
        private Mesh mesh;
        private Object[] previous;

        [SetUp]
        public void SetUp()
        {
            previous=Selection.objects;
            root=new GameObject("Face");
            skin=root.AddComponent<SkinnedMeshRenderer>();
            mesh=new Mesh();
            mesh.vertices=new[]{Vector3.zero,Vector3.right,Vector3.up};
            mesh.triangles=new[]{0,1,2};
            void Shape(string name,Vector3 delta)=>mesh.AddBlendShapeFrame(name,100,
                new[]{Vector3.zero,Vector3.zero,delta},null,null);
            Shape("Smile",0.2f*Vector3.up);
            Shape("Collapsed",Vector3.down);
            Shape("Empty",Vector3.zero);
            skin.sharedMesh=mesh;
            Selection.activeGameObject=root;
        }

        [TearDown]
        public void TearDown()
        {
            Selection.objects=previous;
            Object.DestroyImmediate(root);
            Object.DestroyImmediate(mesh);
        }

        [Test]
        public void SecondaryOffsetRequiresExclusiveChainAndRollsBack()
        {
            Transform Child(string name,Transform parent)
            {
                var child=new GameObject(name).transform;
                child.SetParent(parent,false);
                return child;
            }
            var head=Child("Head",root.transform);
            var tuft=Child("Tuft",head);
            var hair=Child("Locks",root.transform).gameObject.AddComponent<SkinnedMeshRenderer>();
            mesh.bindposes=new[]{Matrix4x4.identity};
            var weight=new BoneWeight { weight0=1 };
            mesh.boneWeights=new[]{weight,weight,weight};
            hair.sharedMesh=mesh;
            hair.bones=new[]{tuft};
            var edit=JArray.Parse("[{'kind':'hairOffset','renderer':'Locks','chain':'Tuft','x':0.01,'y':0,'z':0}]");
            skin.bones=new[]{tuft};
            Assert.Throws<ArgumentException>(()=>UnityCharacterEdits.Apply(root,edit));
            Assert.IsEmpty(UnityCharacterEdits.HeadBranches(root));
            skin.bones=new[]{head};
            Assert.AreEqual("Tuft",(string)UnityCharacterEdits.HeadBranches(root)[0]["chain"]);
            Undo.IncrementCurrentGroup();
            UnityCharacterEdits.Apply(root,edit);
            Assert.AreEqual(.01f,tuft.localPosition.x,.00001f);
            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            Assert.AreEqual(Vector3.zero,tuft.localPosition);
            edit[0]["y"]=.03;
            Assert.Throws<ArgumentException>(()=>UnityCharacterEdits.Apply(root,edit));
        }

        [Test]
        public void ReferenceHeadsNormalizesZoomAndRejectsConflictingOrTinyViews()
        {
            float Fit(string rows)=>UnityCharacterEdits.ReferenceHeads(JArray.Parse(rows));
            Assert.AreEqual(7f,Fit("[[0,100,700],[40,90,390]]"));
            Assert.AreEqual(7f,Fit("[[0,100,700],[40,90,390],[0,100,740]]"));
            Assert.Throws<ArgumentException>(()=>Fit("[[0,100,700],[0,100,810]]"));
            Assert.Throws<ArgumentException>(()=>Fit("[[0,10,70],[0,100,700]]"));
            Assert.Throws<ArgumentException>(()=>Fit("[[0,100,700]]"));
        }

        [Test]
        public void BindFieldLeavesSourceAndOtherRegionsAlone()
        {
            using var sample=new SkinnedSample();
            var src=sample.Mesh;
            Assert.Throws<ArgumentException>(()=>UnityCharacterSkin.OffsetCopy(sample.Skin,sample.Head,p=>Vector3.up,2));
            src.ClearBlendShapes();
            var original=src.vertices;
            Mesh Copy(float limit)=>UnityCharacterSkin.OffsetCopy(sample.Skin,sample.Head,
                p=>p.y<-.5f ? Vector3.zero : Vector3.right*.02f,limit);
            Assert.Throws<ArgumentException>(()=>Copy(.01f));
            var copy=Copy(.03f);
            try
            {
                CollectionAssert.AreEqual(original,src.vertices);
                CollectionAssert.AreEqual(src.boneWeights,copy.boneWeights);
                CollectionAssert.AreEqual(src.bindposes,copy.bindposes);
                CollectionAssert.AreEqual(src.triangles,copy.triangles);
                Assert.AreEqual(original[0],copy.vertices[0]);
                Assert.AreEqual(original[3].x+.02f,copy.vertices[3].x,.00001f);
            }
            finally { Object.DestroyImmediate(copy); }
        }

        [Test]
        public void HairEnvelopeScalesWithJointUnitsAndLimitsTravel()
        {
            using var sample=new SkinnedSample();
            sample.Mesh.ClearBlendShapes();
            Mesh Shape(float scale,float budget)
            {
                var v=sample.Mesh.vertices;
                v[3]=sample.Head.position+new Vector3(0,.1f,.4f)*scale;
                sample.Mesh.vertices=v;
                return UnityCharacterSkin.ShortHairCopy(sample.Skin,sample.Head,scale,0,0,0,0,
                    Vector3.up*.05f*scale,0,budget);
            }
            foreach (float scale in new[]{.25f,1f})
            {
                var copy=Shape(scale,.1f*scale);
                try { Assert.AreEqual(.05f*scale,copy.vertices[3].y-sample.Mesh.vertices[3].y,.00001f); }
                finally { Object.DestroyImmediate(copy); }
                Assert.Throws<ArgumentException>(()=>Shape(scale,.01f*scale));
            }
        }

        [Test]
        public void FaceContourSeparatesCheekJawAndChinAndPreservesMorphs()
        {
            using var sample=new SkinnedSample();
            var m=sample.Mesh;
            var p=m.vertices;
            p[3]=sample.Head.position+new Vector3(.9f,.56f,1);
            p[4]=sample.Head.position+new Vector3(-.7f,.26f,1);
            p[5]=sample.Head.position+Vector3.forward;
            m.vertices=p;
            for (int k=0;k<3;k++)
            {
                var copy=UnityCharacterSkin.FaceContourCopy(sample.Skin,sample.Head,0,1,0,1,
                    k==0?.1f:0,k==1?.1f:0,k==2?.1f:0);
                try
                {
                    Assert.AreEqual(m.blendShapeCount,copy.blendShapeCount);
                    for (int j=0;j<3;j++)
                        Assert.AreEqual(j==k?.1f:0,Vector3.Distance(copy.vertices[j+3],p[j+3]),1e-5f);
                    CollectionAssert.AreEqual(p,m.vertices);
                }
                finally { Object.DestroyImmediate(copy); }
            }
        }

        [Test]
        public void LayeredLocksKeepRootAndSplitTipTogether()
        {
            using var sample=new SkinnedSample();
            sample.Mesh.ClearBlendShapes();
            var p=sample.Head.position;
            sample.Mesh.vertices=new[]{p+Vector3.up,p+Vector3.right+Vector3.up,p+Vector3.forward,
                p+Vector3.up,p+Vector3.left+Vector3.up,p+Vector3.forward};
            sample.Mesh.triangles=new[]{0,1,2,3,4,5};
            var copy=UnityCharacterSkin.LayeredHairCopy(sample.Skin,sample.Head,1,.1f,.05f,.05f);
            try
            {
                Assert.AreEqual(sample.Mesh.vertices[0],copy.vertices[0]);
                Assert.AreEqual(copy.vertices[2],copy.vertices[5]);
                Assert.AreNotEqual(sample.Mesh.vertices[2],copy.vertices[2]);
            }
            finally { Object.DestroyImmediate(copy); }
        }

        [Test]
        public void HairLayersRejectNonTriangleInputBeforeTraversal()
        {
            using var sample=new SkinnedSample();
            sample.Mesh.ClearBlendShapes();
            sample.Mesh.SetIndices(new[]{0,1},MeshTopology.Lines,0);
            StringAssert.Contains("triangle",Assert.Throws<ArgumentException>(()=>
                UnityCharacterSkin.LayeredHairCopy(sample.Skin,sample.Head,1,.1f,.05f,.05f)).Message);
        }

        [Test]
        public void FaceSlotFollowsGeometryAndRejectsDuplicateCoverage()
        {
            using var sample=new SkinnedSample();
            var mesh=sample.Mesh;
            mesh.ClearBlendShapes();
            var v=new Vector3[9];
            for (int i=0;i<9;i++)
                v[i]=sample.Head.position+new Vector3((i/3-1)*.75f,i/3==1?0:.5f,1+i*.01f);
            mesh.vertices=v;
            mesh.subMeshCount=2;
            mesh.SetTriangles(new[]{0,1,2},0);
            int Slot()=>UnityCharacterSkin.ResolveFaceSlot(sample.Skin,sample.Head,1,0,1);
            mesh.SetTriangles(new[]{3,4,5},1);
            Assert.Throws<ArgumentException>(()=>Slot());
            var all=new[]{0,1,2,3,4,5,6,7,8};
            mesh.SetTriangles(all,1);
            var measured=UnityCharacterSkin.MeasureFaceSurface(sample.Skin,sample.Head,1,1);
            Assert.AreEqual(1,measured.slot);
            Assert.AreEqual(0,measured.chinY);
            Assert.Throws<ArgumentException>(()=>UnityCharacterSkin.MeasureFaceSurface(sample.Skin,sample.Head,4,1));
            Assert.AreEqual(1,Slot());
            mesh.SetTriangles(all,0);
            Assert.Throws<ArgumentException>(()=>Slot());
        }

        private const string Preview="{'mode':'character','action':'preview','edits':[{'kind':'blendShape','name':'Smile','weight':60}]}";
        private JObject Apply(JToken ticket)=>UnityModelAgent.Run(root,
            new JObject { ["mode"]="character",["action"]="apply",["ticket"]=ticket }.ToString());

        [Test]
        public void DefaultAnalyzeIsReadOnlyAndFindsSkinWithoutSkeleton()
        {
            var result=UnityModelAgent.Run(root,"{}");
            Assert.AreEqual("character",(string)result["mode"]);
            Assert.AreEqual(3,((JArray)result["analysis"]["skin"]["skins"][0]["blendShapes"]).Count);
            Assert.Throws<ArgumentException>(()=>UnityModelAgent.Run(root,Preview.Replace("character","analyze")));
            Assert.AreEqual(0,skin.GetBlendShapeWeight(0));
        }

        [Test]
        public void UnsupportedExpressionAndMixedRawChannelsFailBeforeWriting()
        {
            const string request="{'mode':'character','action':'edit','edits':[{'kind':'expression','weights':{'preset:happy':0.6}}]}";
            var ex=Assert.Throws<ArgumentException>(()=>UnityModelAgent.Run(root,request));
            StringAssert.Contains("shape.character.expression",ex.Message);
            var mixed=JObject.Parse(request);
            ((JArray)mixed["edits"]).AddFirst(JObject.Parse(Preview)["edits"][0]);
            ex=Assert.Throws<ArgumentException>(()=>UnityModelAgent.Run(root,mixed.ToString()));
            StringAssert.Contains("separate transactions",ex.Message);
            Assert.AreEqual(0,skin.GetBlendShapeWeight(0));
        }

        [Test]
        public void CompactInspectListsRealChannelsAndMaterialSlotsWithoutSessionIds()
        {
            skin.SetBlendShapeWeight(0,15);
            skin.sharedMaterials=new Material[]{null};
            var result=UnityModelAgent.Run(root,"{'mode':'character','compact':true}");
            var info=result["analysis"];
            var part=info["skin"]["skins"][0];
            CollectionAssert.AreEqual(new[]{"Smile","Collapsed","Empty"},part["channels"].ToObject<string[]>());
            Assert.AreEqual(15,(int)part["active"][0]["weight"]);
            Assert.AreEqual("Smile",(string)part["active"][0]["name"]);
            Assert.AreEqual(JTokenType.Null,part["materials"][0].Type);
            Assert.IsEmpty((JArray)info["rig"]["roles"]);
            Assert.IsNull(part["id"]);
            Assert.IsNull(part["blendShapes"]);
            Assert.IsTrue((bool)info["skin"]["valid"]);
            Assert.AreEqual(15,skin.GetBlendShapeWeight(0));
            Assert.Throws<ArgumentException>(()=>UnityModelAgent.Run(root,"{'mode':'character','compact':true,'includeBindings':true}"));
            Assert.Throws<ArgumentException>(()=>UnityModelAgent.Run(root,"{'mode':'character','compact':'true'}"));
        }

        [Test]
        public void CompactPreviewAndApplyRetainChecksAndReportLiveWeights()
        {
            var plan=JObject.Parse(Preview);
            plan["compact"]=true;
            var result=UnityModelAgent.Run(root,plan.ToString());
            Assert.IsEmpty((JArray)result["analysis"]["skin"]["skins"][0]["active"]);
            Assert.AreEqual(60,(int)result["after"]["skin"]["skins"][0]["active"][0]["weight"]);
            Assert.AreEqual(0,skin.GetBlendShapeWeight(0));
            var applied=Apply(result["ticket"]);
            Assert.IsTrue((bool)applied["compact"]);
            Assert.AreEqual(1,(int)applied["verification"]["movedVertices"]);
            Assert.AreEqual(60,skin.GetBlendShapeWeight(0));
            Undo.PerformUndo();
            Assert.AreEqual(0,skin.GetBlendShapeWeight(0));
        }

        [Test]
        public void PreviewMeasuresBakedVerticesAndTicketIsSingleUse()
        {
            var preview=UnityModelAgent.Run(root,Preview);
            Assert.AreEqual(0,skin.GetBlendShapeWeight(0));
            Assert.AreEqual(1,(int)preview["verification"]["movedVertices"]);
            Assert.AreEqual(0.12f,(float)preview["verification"]["maxDisplacement"],1e-5);
            var result=Apply(preview["ticket"]);
            Assert.IsTrue((bool)result["applied"]);
            Assert.AreEqual(60,skin.GetBlendShapeWeight(0));
            Assert.AreSame(mesh,skin.sharedMesh);
            Assert.Throws<InvalidOperationException>(()=>Apply(preview["ticket"]));
            Undo.PerformUndo();
            Assert.AreEqual(0,skin.GetBlendShapeWeight(0));
        }

        [Test]
        public void WorldSpaceDisplacementAppliesImportedScaleOnlyOnce()
        {
            var joint=new GameObject("Head").transform;
            joint.SetParent(root.transform,false);
            mesh.bindposes=new[]{Matrix4x4.identity};
            var weight=new BoneWeight { weight0=1 };
            mesh.boneWeights=new[]{weight,weight,weight};
            skin.bones=new[]{joint};
            root.transform.localScale=Vector3.one*10;
            var result=UnityModelAgent.Run(root,Preview);
            Assert.AreEqual(1.2f,(float)result["verification"]["maxDisplacement"],1e-4f);
        }

        [Test]
        public void AChangedMorphRejectsOldTicket()
        {
            var plan=UnityModelAgent.Run(root,Preview);
            skin.SetBlendShapeWeight(0,4);
            Assert.Throws<InvalidOperationException>(()=>Apply(plan["ticket"]));
            Assert.AreEqual(4,skin.GetBlendShapeWeight(0));
        }

        [TestCase("Collapsed","collapse")]
        [TestCase("Empty","noChange")]
        public void DegeneracyAndMissingMotionRollBack(string shape,string code)
        {
            var request=Preview.Replace("preview","edit").Replace("Smile",shape).Replace("60","100");
            var ex=Assert.Throws<InvalidOperationException>(()=>UnityModelAgent.Run(root,request));
            StringAssert.Contains(code,ex.Message);
            Assert.AreEqual(0,skin.GetBlendShapeWeight(mesh.GetBlendShapeIndex(shape)));
        }

        [Test]
        public void ExcessDisplacementRevertsEveryStep()
        {
            var request=JObject.Parse(Preview);
            request["action"]="edit";
            request["maxDisplacement"]=0.01;
            ((JArray)request["edits"]).Add(JObject.Parse("{'kind':'blendShape','name':'Collapsed','weight':5}"));
            var ex=Assert.Throws<InvalidOperationException>(()=>UnityModelAgent.Run(root,request.ToString()));
            StringAssert.Contains("displacement",ex.Message);
            Assert.AreEqual(0,skin.GetBlendShapeWeight(0));
            Assert.AreEqual(0,skin.GetBlendShapeWeight(1));
        }
    }
}
