using System;
using System.Linq;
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

        [TestCase("static")]
        [TestCase("assembly")]
        public void CenterBoxSeparatesRowsByWorldBoundsAndRejectsLateIntruders(string kind)
        {
            root.transform.position=new Vector3(12,1,0);
            a.position=new Vector3(7,1,3);
            b.position=new Vector3(12,1,3);
            c.position=new Vector3(14,1,3.3f);
            var query=JObject.Parse("{'action':'inventory','centerBox':[[7,0,3],[15,2,3]],'expectedCount':2}");
            query["kind"]=kind;
            var page=UnitySceneFleet.Run(root,query);
            Assert.AreEqual(2,(int)page["matched"]);
            query.Remove("action");
            query["revision"]=page["revision"];
            var plan=UnitySceneFleet.Run(root,new JObject { ["action"]="layout",["query"]=query,["axis"]="x",["gap"]=1 });
            c.position=new Vector3(14,1,3);
            Assert.Throws<System.InvalidOperationException>(()=>UnityEditPreview.Apply(root,(string)plan["ticket"]));
            Assert.AreEqual(12,b.position.x);
            query["action"]="inventory";
            query["centerBox"][0][0]=16;
            Assert.Throws<System.ArgumentException>(()=>UnitySceneFleet.Run(root,query));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ShotCoverageDoesNotNarrowTheSelectionOrAuthorizeLayout(bool orthographic)
        {
            var eye=new GameObject("Shot").AddComponent<Camera>();
            try
            {
                eye.enabled=false;
                eye.transform.position=Vector3.back*6;
                eye.aspect=1;
                eye.orthographic=orthographic;
                eye.orthographicSize=3;
                eye.cullingMask=~(1<<9);
                a.position=Vector3.zero;
                b.position=Vector3.right*20;
                c.gameObject.layer=9;
                var query=JObject.Parse("{'action':'inventory','kind':'static','expectedCount':3}");
                var plain=UnitySceneFleet.Run(root,query);
                var page=UnitySceneFleet.InspectFrame(root,query,eye);
                Assert.AreEqual((string)plain["revision"],(string)page["revision"]);
                Assert.IsNull(plain["rows"][0]["framing"]);
                CollectionAssert.AreEqual(new[]{"intersectsFrustum","outsideFrustum","layerExcluded"},
                    page["rows"].Select(r=>(string)r["framing"]));
                eye.transform.position+=Vector3.right*20;
                query["revision"]=page["revision"];
                var moved=UnitySceneFleet.InspectFrame(root,query,eye);
                Assert.AreEqual("outsideFrustum",(string)moved["rows"][0]["framing"]);
                Assert.AreEqual("intersectsFrustum",(string)moved["rows"][1]["framing"]);
                query.Remove("revision");
                b.gameObject.SetActive(false);
                Assert.AreEqual("unavailable",(string)UnitySceneFleet.InspectFrame(root,query,eye)["rows"][1]["framing"]);
                Assert.Throws<ArgumentException>(()=>UnitySceneFleet.InspectFrame(root,query,null));
                query["action"]="layout";
                Assert.Throws<ArgumentException>(()=>UnitySceneFleet.InspectFrame(root,query,eye));
            }
            finally { Object.DestroyImmediate(eye.gameObject); }
        }

        [TestCase("motion")]
        [TestCase("projection")]
        [TestCase("layer")]
        [TestCase("output")]
        public void ChangedShotConsumesLayoutTicketBeforeWriting(string reason)
        {
            var camera=new GameObject("Shot").AddComponent<Camera>();
            var rt=new RenderTexture(128,128,16);
            try
            {
                bool checkedResult=false;
                var plan=UnitySceneFleet.PreviewCheckedLayout(root,FrameRequest(),camera,()=>checkedResult=true);
                if (reason=="motion") camera.transform.position+=Vector3.up;
                if (reason=="projection") camera.fieldOfView+=5;
                if (reason=="layer") camera.cullingMask=0;
                if (reason=="output") camera.targetTexture=rt;
                string ticket=(string)plan["ticket"];
                StringAssert.Contains("frameChanged",Assert.Throws<InvalidOperationException>(()=>
                    UnityEditPreview.Apply(root,ticket)).Message);
                Assert.IsFalse(checkedResult);
                Assert.AreEqual(Vector3.zero,b.position);
                Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,ticket));
            }
            finally { Object.DestroyImmediate(camera.gameObject); Object.DestroyImmediate(rt); }
        }

        private JObject FrameRequest()
        {
            var q=JObject.Parse("{'action':'inventory','kind':'static','expectedCount':3}");
            q["revision"]=UnitySceneFleet.Run(root,q)["revision"];
            q.Remove("action");
            return new JObject { ["action"]="layout", ["query"]=q, ["axis"]="x", ["gap"]=1 };
        }

        [TestCase("reject")]
        [TestCase("throw")]
        [TestCase("pass")]
        public void PostLayoutCheckSeesFinalGroupAndVetoRestoresAllTargets(string mode)
        {
            var camera=new GameObject("Shot").AddComponent<Camera>();
            try
            {
                int calls=0;
                var plan=UnitySceneFleet.PreviewCheckedLayout(root,FrameRequest(),camera,()=>
                {
                    calls++;
                    Assert.Greater(b.position.x,0);
                    Assert.Greater(c.position.x,b.position.x);
                    if (mode=="throw") throw new InvalidOperationException("renderer failed");
                    return mode=="pass";
                });
                Assert.AreEqual(0,calls);
                string token=(string)plan["ticket"];
                if (mode=="pass")
                {
                    UnityEditPreview.Apply(root,token);
                    Undo.PerformUndo();
                }
                else Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,token));
                Assert.AreEqual(1,calls);
                Assert.AreEqual(Vector3.zero,b.position);
                Assert.AreEqual(Vector3.zero,c.position);
                Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,token));
            }
            finally { Object.DestroyImmediate(camera.gameObject); }
        }

        [Test]
        public void UnrelatedFrameDriftCannotApproveAnInvisibleLayout()
        {
            var camera=new GameObject("Shot").AddComponent<Camera>();
            var output=new RenderTexture(16,8,16);
            try
            {
                camera.enabled=false;
                camera.targetTexture=output;
                var pixels=new Color32[16*8];
                int movedFrames=0;
                Color32[] Capture()
                {
                    if (b.position.x>0) movedFrames++;
                    return pixels;
                }
                var plan=UnitySceneFleet.PreviewCheckedLayout(root,FrameRequest(),camera,
                    Capture,new RectInt(0,0,16,8),1);
                pixels[0]=new Color32(8,0,0,255);
                string ticket=(string)plan["ticket"];
                StringAssert.Contains("frameChanged",Assert.Throws<InvalidOperationException>(()=>
                    UnityEditPreview.Apply(root,ticket)).Message);
                Assert.AreEqual(0,movedFrames);
                Assert.AreEqual(Vector3.zero,b.position);
                Assert.AreEqual(8,pixels[0].r);
                Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,ticket));
                var fresh=UnitySceneFleet.PreviewCheckedLayout(root,FrameRequest(),camera,
                    Capture,new RectInt(0,0,16,8),1);
                StringAssert.Contains("0 changed pixels",Assert.Throws<InvalidOperationException>(()=>
                    UnityEditPreview.Apply(root,(string)fresh["ticket"])).Message);
                Assert.AreEqual(1,movedFrames);
                Assert.AreEqual(Vector3.zero,b.position);
                Assert.AreEqual(Vector3.zero,c.position);
            }
            finally { Object.DestroyImmediate(camera.gameObject); Object.DestroyImmediate(output); }
        }

        [TestCase("visible")]
        [TestCase("outside")]
        [TestCase("cumulative")]
        [TestCase("noise")]
        [TestCase("truncated")]
        [TestCase("veto")]
        public void LayoutComparesTheImmediateFrameAndRollsBackBudgetFailures(string kind)
        {
            var camera=new GameObject("Shot").AddComponent<Camera>();
            var output=new RenderTexture(16,8,16);
            try
            {
                camera.enabled=false;
                camera.targetTexture=output;
                var pixels=new Color32[16*8];
                int calls=0,checks=0;
                Color32[] Capture()
                {
                    calls++;
                    if (calls==2) pixels[112]=new Color32(7,0,0,255);
                    if (kind=="cumulative") pixels[0]=new Color32(0,(byte)((calls-1)*7),0,255);
                    if (calls==3)
                    {
                        Assert.Greater(b.position.x,0);
                        if (kind=="truncated") return Array.Empty<Color32>();
                        pixels[112]=new Color32((byte)(kind=="noise" ? 8 : 15),0,0,255);
                        if (kind=="outside") pixels[0]=new Color32(0,8,0,255);
                    }
                    return pixels;
                }
                var plan=UnitySceneFleet.PreviewCheckedLayout(root,FrameRequest(),camera,Capture,
                    new RectInt(0,0,1,1),1,accept:()=>{checks++;return kind!="veto";});
                Assert.AreEqual(1,calls);
                Assert.AreEqual(8,(int)plan["frameLimits"]["channelThreshold"]);
                string ticket=(string)plan["ticket"];
                if (kind=="visible")
                {
                    Assert.AreEqual(2,UnityEditPreview.Apply(root,ticket));
                    Undo.PerformUndo();
                }
                else Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,ticket));
                Assert.AreEqual(3,calls);
                Assert.AreEqual(kind is "visible" or "veto" ? 1 : 0,checks);
                Assert.AreEqual(Vector3.zero,b.position);
                Assert.AreEqual(Vector3.zero,c.position);
                Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,ticket));
            }
            finally { Object.DestroyImmediate(camera.gameObject); Object.DestroyImmediate(output); }
        }

        [Test]
        public void InvalidFrameLimitsClearEarlierTicketsWithoutCapturing()
        {
            var camera=new GameObject("Shot").AddComponent<Camera>();
            try
            {
                var request=FrameRequest();
                var plan=UnitySceneFleet.PreviewCheckedLayout(root,request,camera,()=>true);
                var region=new RectInt(1,0,int.MaxValue,1);
                Assert.Throws<ArgumentException>(()=>UnitySceneFleet.PreviewCheckedLayout(root,request,camera,
                    ()=>throw new Exception("unexpected capture"),region,1));
                Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,(string)plan["ticket"]));
            }
            finally { Object.DestroyImmediate(camera.gameObject); }
        }

        [Test]
        public void StaticQueryDistinguishesGeneratedTextFromBrokenMeshRenderers()
        {
            var label=new GameObject("Case sign");
            label.transform.SetParent(root.transform,false);
            label.AddComponent<TextMesh>().text="A12";
            Assert.IsTrue(label.GetComponent<MeshRenderer>());
            var query=JObject.Parse("{'action':'inventory','kind':'static','expectedCount':3}");
            var page=UnitySceneFleet.Run(root,query);
            Assert.AreEqual(3,(int)page["matched"]);
            Assert.AreEqual(0,(int?)page["skippedCount"]??0);

            query.Remove("action");
            query["revision"]=page["revision"];
            var preview=UnitySceneFleet.Run(root,new JObject {
                ["action"]="layout",["query"]=query,["axis"]="x",["gap"]=1 });
            Assert.IsNotNull(preview["ticket"]);
            Assert.AreEqual(Vector3.zero,label.transform.position);
            query.Remove("revision");
            query["action"]="inventory";
            query["expectedCount"]=4;
            Object.DestroyImmediate(label.GetComponent<TextMesh>());
            Assert.IsTrue(label.GetComponent<MeshRenderer>());
            StringAssert.Contains("missingMesh",Assert.Throws<InvalidOperationException>(()=>
                UnitySceneFleet.Run(root,query)).Message);
        }

        [Test]
        public void MissingRendererGeometryIsNotAnEmptyRowOrAZeroSizeObstacle()
        {
            a.position=Vector3.left*2;
            c.GetComponent<MeshFilter>().sharedMesh=null;
            var query=JObject.Parse("{'action':'inventory','kind':'static'}");
            var page=UnitySceneFleet.Run(root,query);
            Assert.AreEqual(2,(int)page["matched"]);
            Assert.AreEqual(1,(int)page["skippedCount"]);
            Assert.AreEqual("missingMesh",(string)page["skipped"][0]["reason"]);
            query["expectedCount"]=3;
            StringAssert.Contains("missingMesh",Assert.Throws<System.InvalidOperationException>(()=>
                UnitySceneFleet.Run(root,query)).Message);
            query.Remove("action");
            query["expectedCount"]=2;
            query["revision"]=page["revision"];
            Assert.Throws<System.ArgumentException>(()=>UnitySceneFleet.Run(root,new JObject {
                ["action"]="layout",["query"]=query,["axis"]="x",["gap"]=1 }));
        }

        [Test]
        public void SharedAssemblyLayoutThenGuardedEditCanUndoIndependently()
        {
            root.transform.rotation=Quaternion.Euler(0,29,0);
            root.transform.localScale=new Vector3(2,1,.5f);
            a.name=b.name=c.name="Case";
            b.localRotation=Quaternion.Euler(0,15,0);
            c.localRotation=Quaternion.Euler(0,30,0);
            b.position=new Vector3(8,0,1);
            c.position=new Vector3(16,0,2);
            var original=b.position;
            Mesh MeshOf(Transform node)=>node.GetComponent<MeshFilter>().sharedMesh;
            Bounds Box(Transform node)=>node.GetComponent<Renderer>().bounds;
            var shared=MeshOf(b);
            var id=(string)UnityModelPlanner.InspectGuarded(b.gameObject)["regions"][0]["guardedId"];
            var query=JObject.Parse("{'action':'inventory','kind':'assembly','exactName':'Case'}");
            query["underId"]=UnitySessionId.Selector(root.transform);
            query["revision"]=UnitySceneFleet.Run(root,query)["revision"];
            query.Remove("action");
            var plan=UnitySceneFleet.Run(root,new JObject {
                ["action"]="layout",["query"]=query,["axis"]="x",["gap"]=.35 });
            Assert.AreEqual(2,UnityEditPreview.Apply(root,(string)plan["ticket"]));
            Assert.AreEqual(.35f,Box(b).min.x-Box(a).max.x,.00001);
            Assert.AreEqual(.35f,Box(c).min.x-Box(b).max.x,.00001);
            var placed=b.position;
            var preview=UnityModelPlanner.Plan(b.gameObject,"move "+id+" up 5cm");
            UnityEditPreview.Apply(b.gameObject,(string)preview["ticket"]);
            Assert.AreNotSame(shared,MeshOf(b));
            Assert.AreSame(shared,MeshOf(a));
            Assert.AreSame(shared,MeshOf(c));
            Undo.PerformUndo();
            Assert.AreSame(shared,MeshOf(b));
            Assert.AreEqual(placed,b.position);
            Undo.PerformUndo();
            Assert.AreEqual(original,b.position);
        }

        private static JObject Sight()=>JObject.Parse(
            "{'action':'inventory','kind':'static','name':'Case','visibleFrom':[0,0,-10]}");

        [Test]
        public void SightUsesFilteredOutMeshesWithoutCollidersAndIgnoresDisabledRenderers()
        {
            b.position=Vector3.right*4;
            c.position=Vector3.back*5;
            Object.DestroyImmediate(c.GetComponent<Collider>());
            var page=UnitySceneFleet.Run(root,Sight());
            Assert.AreEqual(1,(int)page["matched"]);
            var row=page["rows"][0];
            Assert.AreEqual("Case2",(string)row["name"]);
            Assert.AreEqual(3,row["sightPoint"].Count());
            Assert.That((int)row["sightTests"],Is.InRange(1,5));
            c.GetComponent<Renderer>().enabled=false;
            Assert.AreEqual(2,(int)UnitySceneFleet.Run(root,Sight())["matched"]);
        }

        [TestCase(0f)]
        [TestCase(30f)]
        public void SightFindsExposedEdgesWhenAllFaceSamplesAreBlocked(float angle)
        {
            b.gameObject.SetActive(false);
            c.position=Vector3.back*5;
            var quad=GameObject.CreatePrimitive(PrimitiveType.Quad);
            a.GetComponent<MeshFilter>().sharedMesh=quad.GetComponent<MeshFilter>().sharedMesh;
            Object.DestroyImmediate(quad);
            a.rotation=Quaternion.Euler(0,0,angle);
            c.rotation=a.rotation;
            c.localScale=new Vector3(.38f,2,.1f);
            var page=UnitySceneFleet.Run(root,Sight());
            Assert.AreEqual(1,(int)page["matched"]);
            var row=page["rows"][0];
            Assert.Greater((int)row["sightTests"],2);
            var point=row["sightPoint"].Values<float>().ToArray();
            Assert.Greater(Mathf.Abs(a.InverseTransformPoint(new Vector3(point[0],point[1],point[2])).x),.38f);
            c.localScale=new Vector3(.6f,2,.1f);
            Assert.AreEqual(0,(int)UnitySceneFleet.Run(root,Sight())["matched"]);
        }

        [Test]
        public void DensePlanarBlockersKeepNearestHitAndStayWithinSightBudget()
        {
            b.gameObject.SetActive(false);
            c.gameObject.SetActive(false);
            var mesh=new Mesh();
            try
            {
                const int strips=500;
                var vertices=new Vector3[4*strips];
                var triangles=new int[6*strips*40];
                for (int i=0;i<strips;i++)
                {
                    float x=2f*i/strips-1, end=2f*(i+1)/strips-1;
                    int j=4*i;
                    vertices[j]=new Vector3(x,-1,0);
                    vertices[j+1]=new Vector3(end,-1,0);
                    vertices[j+2]=new Vector3(x,1,0);
                    vertices[j+3]=new Vector3(end,1,0);
                    var pair=new[]{j,j+1,j+2,j+2,j+1,j+3};
                    for (int n=0;n<40;n++) pair.CopyTo(triangles,(40*i+n)*6);
                }
                mesh.vertices=vertices;
                mesh.triangles=triangles;
                a.GetComponent<MeshFilter>().sharedMesh=mesh;
                for (int i=1;i<12;i++) Object.Instantiate(a,root.transform).position=Vector3.forward*i;
                var page=UnitySceneFleet.Run(root,Sight());
                Assert.AreEqual(1,(int)page["matched"]);
                Assert.AreEqual(0,(float)page["rows"][0]["sightPoint"][2],.0001f);
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void DetailedMeshUsesProjectedExtremesBeyondHiddenCenters()
        {
            b.gameObject.SetActive(false);
            c.position=Vector3.back*5;
            c.localScale=new Vector3(.5f,2,.1f);
            var mesh=new Mesh();
            try
            {
                var vertices=new Vector3[150*3];
                for (int i=0;i<150;i++)
                {
                    var center=new Vector3(i==149 ? 1 : 0,i*.002f,0);
                    vertices[3*i]=center;
                    vertices[3*i+1]=center+Vector3.right*.02f;
                    vertices[3*i+2]=center+Vector3.up*.02f;
                }
                mesh.vertices=vertices;
                mesh.triangles=Enumerable.Range(0,vertices.Length).ToArray();
                a.GetComponent<MeshFilter>().sharedMesh=mesh;
                var page=UnitySceneFleet.Run(root,Sight());
                Assert.AreEqual(1,(int)page["matched"]);
                Assert.That((int)page["rows"][0]["sightTests"],Is.InRange(6,13));
                Assert.GreaterOrEqual((float)page["rows"][0]["sightPoint"][0],1f);
                c.localScale=Vector3.one*2;
                Assert.AreEqual(0,(int)UnitySceneFleet.Run(root,Sight())["matched"]);
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void SightChecksTriangleHolesAndSameBoundsGeometryChanges()
        {
            b.position=Vector3.right*8;
            c.position=Vector3.back*5;
            var mesh=new Mesh();
            try
            {
                mesh.vertices=new[]{new Vector3(-2,-2,0),new Vector3(2,-2,0),new Vector3(2,2,0),
                    new Vector3(-2,2,0),new Vector3(-2,-1,0),new Vector3(2,1,0)};
                mesh.triangles=new[]{0,1,4,2,3,5}; // An open line through the center despite the box.
                c.GetComponent<MeshFilter>().sharedMesh=mesh;
                var request=Sight();
                request["limit"]=1;
                var page=UnitySceneFleet.Run(root,request);
                Assert.AreEqual(2,(int)page["matched"]);
                request["offset"]=1;
                Assert.Throws<ArgumentException>(()=>UnitySceneFleet.Run(root,request));
                request["revision"]=page["revision"];
                Assert.AreEqual("Case2",(string)UnitySceneFleet.Run(root,request)["rows"][0]["name"]);
                mesh.triangles=new[]{0,1,2,0,2,3};
                Assert.Throws<InvalidOperationException>(()=>UnitySceneFleet.Run(root,request));
                Assert.AreEqual(1,(int)UnitySceneFleet.Run(root,Sight())["matched"]);
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        [TestCase("static")]
        [TestCase("assembly")]
        public void KeepVisibleTestsFinalPositionsBeforeTicketAndOnCommit(string kind)
        {
            a.localScale=Vector3.one*2;
            b.localScale=Vector3.one;
            a.position=Vector3.zero;
            b.position=new Vector3(3,0,4);
            c.position=Vector3.up*10;
            var query=Sight();
            query["kind"]=kind;
            query["visibleFrom"]=new JArray(-10,0,0);
            var page=UnitySceneFleet.Run(root,query);
            Assert.AreEqual(2,(int)page["matched"]);
            query.Remove("action");
            query["revision"]=page["revision"];
            var request=new JObject { ["action"]="layout",["query"]=query,["axis"]="x",["gap"]=.25,
                ["keepVisible"]=true, ["align"]=new JObject { ["z"]="center" } };
            var start=b.position;
            StringAssert.Contains("shape.scene.occluded",Assert.Throws<InvalidOperationException>(()=>
                UnitySceneFleet.Run(root,request)).Message);
            Assert.AreEqual(start,b.position);
            request.Remove("align");
            var plan=UnitySceneFleet.Run(root,request);
            Assert.AreEqual(2,plan["sightAfter"].Count());
            UnityEditPreview.Apply(root,(string)plan["ticket"]);
            Assert.AreNotEqual(start,b.position);
            Undo.PerformUndo();
            Assert.AreEqual(start,b.position);
        }

        [Test]
        public void SightPinsTheObserverAndUnselectedBlockersBeforeApply()
        {
            a.position=Vector3.left*3;
            b.position=Vector3.right*3;
            c.position=Vector3.back*5;
            var filters=Sight();
            filters["revision"]=UnitySceneFleet.Run(root,filters)["revision"];
            filters["visibleFrom"][0]=0.1f;
            Assert.Throws<InvalidOperationException>(()=>UnitySceneFleet.Run(root,filters));
            filters["visibleFrom"][0]=0;
            filters.Remove("action");
            var layout=new JObject { ["action"]="layout",["axis"]="x",["query"]=filters,["gap"]=0.5 };
            var plan=UnitySceneFleet.Run(root,layout);
            c.position+=Vector3.right*1.5f;
            Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,(string)plan["ticket"]));
            Assert.AreEqual(Vector3.right*3,b.position);
        }

        [Test]
        public void SightRejectsMalformedAndIncompatibleSelections()
        {
            var query=Sight();
            query["active"]=false;
            Assert.Throws<ArgumentException>(()=>UnitySceneFleet.Run(root,query));
            query.Remove("active");
            query["visibleFrom"]=new JArray(0,0);
            Assert.Throws<ArgumentException>(()=>UnitySceneFleet.Run(root,query));
        }

        [Test]
        public void AgentArrangesFullSpatialResultAcrossPagesAndUndoesAsOneEdit()
        {
            c.position=Vector3.left*3;
            b.position=Vector3.right*9;
            var wall=Object.Instantiate(c,root.transform);
            wall.name="Wall";
            wall.position=Vector3.right*2;
            var outside=Object.Instantiate(a,root.transform);
            outside.position=Vector3.left*8;
            JObject Agent(JObject json)=>UnityModelAgent.Run(root,json.ToString());
            var filters=JObject.Parse("{'mode':'scene','action':'inventory','kind':'static','name':'Case',"+
                "'limit':1,'spatial':{'direction':'right','maxDistance':15}}");
            filters["spatial"]["referenceId"]=UnitySessionId.Selector(c);
            var page=Agent(filters);
            Assert.AreEqual(2,(int)page["matched"]);
            Assert.AreEqual(1,(int)page["next"]);
            filters.Remove("mode");
            filters.Remove("action");
            filters.Remove("limit");
            filters["revision"]=page["revision"];
            var layout=JObject.Parse("{'mode':'scene','action':'layout','gap':0.25,'axis':'x','skipObstacles':true}");
            layout["query"]=filters;
            layout["avoidIds"]=new JArray(UnitySessionId.Selector(wall));
            var ticket=(string)Agent(layout)["ticket"];
            Assert.AreEqual(Vector3.right*9,b.position);
            Assert.AreEqual(1,UnityEditPreview.Apply(root,ticket));
            Assert.AreEqual(Vector3.right*3.5f,b.position);
            Assert.AreEqual(Vector3.left*8,outside.position);
            Assert.AreEqual(Vector3.right*2,wall.position);
            Assert.Throws<InvalidOperationException>(()=>Agent(layout));
            Undo.PerformUndo();
            Assert.AreEqual(Vector3.right*9,b.position);
        }

        [TestCase("mesh")]
        [TestCase("bounds")]
        [TestCase("renderer")]
        public void StaticRevisionTracksWhatLayoutWillMeasure(string change)
        {
            var layout=Cases();
            var filter=a.GetComponent<MeshFilter>();
            var renderer=a.GetComponent<MeshRenderer>();
            var original=filter.sharedMesh;
            var clone=Object.Instantiate(original);
            try
            {
                if (change=="mesh") filter.sharedMesh=clone;
                if (change=="bounds") renderer.bounds=new Bounds(a.position,Vector3.one*5);
                if (change=="renderer") renderer.enabled=false;
                Assert.Throws<InvalidOperationException>(()=>UnitySceneFleet.Run(root,layout));
            }
            finally { filter.sharedMesh=original; Object.DestroyImmediate(clone); }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void RefusesPartialLodEvenWhenGroupLivesOutsideSelection(bool byQuery)
        {
            var sibling=new GameObject("LOD");
            try
            {
                var lod=sibling.AddComponent<LODGroup>();
                lod.SetLODs(new[]{new LOD(0.5f,new Renderer[]{a.GetComponent<Renderer>()}),
                    new LOD(0.1f,new Renderer[]{b.GetComponent<Renderer>()})});
                var error=Assert.Throws<ArgumentException>(()=>UnitySceneFleet.Run(root,byQuery?Cases():Layout()));
                StringAssert.Contains("shape.scene.lod",error.Message);
                Assert.AreEqual(Vector3.zero,b.position);
            }
            finally { Object.DestroyImmediate(sibling); }
        }

        [Test]
        public void RechecksLodMembershipAtApplyAndAcceptsWholeGroup()
        {
            var ticket=UnitySceneFleet.Run(root,Cases())["ticket"];
            var lod=c.gameObject.AddComponent<LODGroup>();
            lod.SetLODs(new[]{new LOD(0.1f,new Renderer[]{b.GetComponent<Renderer>()})});
            Assert.Throws<ArgumentException>(()=>UnityEditPreview.Apply(root,(string)ticket));
            Assert.AreEqual(Vector3.zero,b.position);
            b.SetParent(c);
            var request=Layout();
            request["ids"][1].Remove();
            var plan=UnitySceneFleet.Run(root,request);
            Assert.AreEqual(1,UnityEditPreview.Apply(root,(string)plan["ticket"]));
            Assert.AreEqual(Vector3.zero,b.localPosition);
            Undo.PerformUndo();
            Assert.AreEqual(Vector3.zero,b.position);
        }

        [Test]
        public void SelectsExactDescendantsWithoutSameNamedSiblings()
        {
            var room=new GameObject("Chair").transform;
            room.SetParent(root.transform);
            a.SetParent(room);
            b.SetParent(room);
            a.name=b.name=c.name="Chair";
            var other=Object.Instantiate(a,room);
            other.name="Chair Back";
            var query=JObject.Parse("{'action':'inventory','exactName':'Chair','kind':'static'}");
            query["underId"]=UnitySessionId.Selector(room);
            var result=UnitySceneFleet.Run(root,query);
            Assert.AreEqual(2,(int)result["matched"]);
            query["revision"]=result["revision"];
            query.Remove("action");
            var plan=UnitySceneFleet.Run(root,new JObject { ["action"]="layout",["query"]=query,["axis"]="x",["gap"]=1 });
            Assert.AreEqual(1,UnityEditPreview.Apply(root,(string)plan["ticket"]));
            Assert.AreEqual(Vector3.right*2.5f,b.position);
            Assert.AreEqual(Vector3.zero,c.position);
            Assert.AreEqual(Vector3.zero,other.position);
            Undo.PerformUndo();
            query["underId"]=UnitySessionId.Selector(root.transform);
            Assert.Throws<InvalidOperationException>(()=>UnitySceneFleet.Run(root,new JObject {
                ["action"]="layout",["query"]=query,["axis"]="x",["gap"]=1 }));
        }

        [Test]
        public void RejectsAmbiguousNameFiltersAndForeignSubtrees()
        {
            var query=JObject.Parse("{'action':'inventory','exactName':'Case1','name':'Case'}");
            Assert.Throws<ArgumentException>(()=>UnitySceneFleet.Run(root,query));
            query.Remove("name");
            query["underId"]=UnitySessionId.Selector(c);
            Assert.Throws<ArgumentException>(()=>UnitySceneFleet.Run(a.gameObject,query));
        }

        private Transform Bundle(Transform item,float x)
        {
            var parent=new GameObject("Lamp").transform;
            parent.SetParent(root.transform);
            parent.position=Vector3.right*x;
            item.SetParent(parent,false);
            var detail=Object.Instantiate(item,parent);
            var lod=parent.gameObject.AddComponent<LODGroup>();
            lod.SetLODs(new[]{new LOD(0.5f,new Renderer[]{item.GetComponent<Renderer>()}),
                              new LOD(0.1f,new Renderer[]{detail.GetComponent<Renderer>()})});
            return parent;
        }

        [Test]
        public void AssemblyMovesLodsAsOneAndPinsDescendants()
        {
            var first=Bundle(a,-3);
            var second=Bundle(b,5);
            var query=JObject.Parse("{'action':'inventory','kind':'assembly','exactName':'Lamp'}");
            query["underId"]=UnitySessionId.Selector(root.transform);
            var page=UnitySceneFleet.Run(root,query);
            Assert.AreEqual(2,(int)page["matched"]);
            Assert.AreEqual(3,(int)page["rows"][0]["members"]);
            Assert.AreEqual(2,(int)page["rows"][1]["surfaces"]);
            query["revision"]=page["revision"];
            query.Remove("action");
            var request=new JObject { ["action"]="layout",["query"]=query,["axis"]="x",["gap"]=0.5 };
            var plan=UnitySceneFleet.Run(root,request);
            Assert.AreEqual(1,UnityEditPreview.Apply(root,(string)plan["ticket"]));
            Assert.AreEqual(-1,second.position.x);
            Assert.AreEqual(Vector3.zero,b.localPosition);
            Assert.AreEqual(Vector3.zero,second.GetChild(1).localPosition);
            Undo.PerformUndo();
            Assert.AreEqual(5,second.position.x);
            plan=UnitySceneFleet.Run(root,request);
            new GameObject("Socket").transform.SetParent(first);
            Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,(string)plan["ticket"]));
            Assert.Throws<InvalidOperationException>(()=>UnitySceneFleet.Run(root,request));
        }

        [Test]
        public void AssemblySupportsSpatialAnchorsAndSkipsDynamicAndHiddenMembers()
        {
            var first=Bundle(a,-3);
            var second=Bundle(b,5);
            var query=JObject.Parse("{'action':'inventory','kind':'assembly','name':'Lamp','spatial':{'direction':'right'}}");
            query["spatial"]["referenceId"]=UnitySessionId.Selector(first);
            var page=UnitySceneFleet.Run(root,query);
            Assert.AreEqual(1,(int)page["matched"]);
            Assert.AreEqual("assembly",(string)page["rows"][0]["kind"]);
            Assert.AreEqual(6.5f,(float)page["rows"][0]["distance"]);
            b.gameObject.SetActive(false);
            Assert.AreEqual(0,(int)UnitySceneFleet.Run(root,query)["matched"]);
            b.gameObject.SetActive(true);
            second.gameObject.AddComponent<Rigidbody>();
            Assert.AreEqual(0,(int)UnitySceneFleet.Run(root,query)["matched"]);
        }

        [Test]
        public void AssemblyCanReturnASightPointOnItsChild()
        {
            var parent=new GameObject("Fixture").transform;
            parent.SetParent(root.transform);
            a.SetParent(parent);
            b.position=Vector3.right*8;
            c.position=Vector3.left*8;
            var query=JObject.Parse("{'action':'inventory','kind':'assembly','name':'Fixture','visibleFrom':[0,0,-5]}");
            var page=UnitySceneFleet.Run(root,query);
            Assert.AreEqual(1,(int)page["matched"]);
            Assert.IsNotNull(page["rows"][0]["sightPoint"]);
        }

        [Test]
        public void RefusesPhysicsAncestorEvenOutsideTheSelection()
        {
            var parent=new GameObject("Driver");
            try
            {
                root.transform.SetParent(parent.transform);
                parent.AddComponent<Rigidbody>();
                var row=UnitySceneFleet.Run(root,JObject.Parse("{'action':'inventory','exactName':'Case2'}"))["rows"][0];
                Assert.AreEqual(UnitySessionId.Selector(parent.transform),(string)row["drivenBy"]);
                foreach (var request in new[]{Cases(),Layout()})
                    StringAssert.Contains("shape.scene.driven",
                        Assert.Throws<ArgumentException>(()=>UnitySceneFleet.Run(root,request)).Message);
            }
            finally { root.transform.SetParent(null); Object.DestroyImmediate(parent); }
        }

        [Test]
        public void RejectsNewAnimationDriverAfterPreviewAndInactiveDescendant()
        {
            var request=Layout();
            var ticket=UnitySceneFleet.Run(root,request)["ticket"];
            var anim=b.gameObject.AddComponent<Animator>();
            anim.enabled=false;
            Assert.Throws<ArgumentException>(()=>UnityEditPreview.Apply(root,(string)ticket));
            Assert.AreEqual(Vector3.zero,b.position);
            Object.DestroyImmediate(anim);
            var child=new GameObject("Driven");
            child.transform.SetParent(c);
            child.SetActive(false);
            child.AddComponent<Animation>();
            Assert.Throws<ArgumentException>(()=>UnitySceneFleet.Run(root,request));
        }

        [Test]
        public void SpatialAssemblyNeverCarriesItsNestedReferenceAlong()
        {
            Bundle(a,0);
            var reference=Bundle(b,5);
            var last=Bundle(c,10);
            var query=JObject.Parse("{'action':'inventory','kind':'assembly','spatial':{'maxDistance':20}}");
            query["spatial"]["referenceId"]=UnitySessionId.Selector(b);
            var page=UnitySceneFleet.Run(root,query);
            Assert.AreEqual(2,(int)page["matched"]);
            query.Remove("action");
            query["revision"]=page["revision"];
            var request=new JObject { ["action"]="layout",["query"]=query,["axis"]="x",["gap"]=1 };
            var plan=UnitySceneFleet.Run(root,request);
            Assert.AreEqual(1,UnityEditPreview.Apply(root,(string)plan["ticket"]));
            Assert.AreEqual(5,reference.position.x);
            Assert.AreEqual(5,b.position.x);
            Assert.AreEqual(2,last.position.x);
            Undo.PerformUndo();
            Assert.AreEqual(10,last.position.x);
        }

        [Test]
        public void IneligibleMeshAssemblyCannotSilentlyShrinkAQuery()
        {
            Bundle(a,0);
            Bundle(b,4);
            var third=Bundle(c,8);
            var query=JObject.Parse("{'action':'inventory','kind':'assembly','exactName':'Lamp'}");
            var driver=third.gameObject.AddComponent<Rigidbody>();
            var page=UnitySceneFleet.Run(root,query);
            Assert.AreEqual(2,(int)page["matched"]);
            Assert.AreEqual(1,(int)page["skippedCount"]);
            Assert.AreEqual("driver",(string)page["skipped"][0]["reason"]);
            Assert.AreEqual(UnitySessionId.Selector(third),(string)page["skipped"][0]["id"]);
            query["revision"]=page["revision"];
            query.Remove("action");
            var layout=new JObject { ["action"]="layout",["query"]=query,["axis"]="x",["gap"]=1 };
            StringAssert.Contains("shape.scene.incomplete",
                Assert.Throws<ArgumentException>(()=>UnitySceneFleet.Run(root,layout)).Message);
            Object.DestroyImmediate(driver);
            Assert.Throws<InvalidOperationException>(()=>UnitySceneFleet.Run(root,layout));
            Assert.AreEqual(4,b.position.x);
        }

        [Test]
        public void PreviewReportsNestedImpactAndPredictedWorldBounds()
        {
            var first=Bundle(a,0);
            var second=Bundle(b,5);
            var request=Layout();
            request["ids"]=new JArray(UnitySessionId.Selector(first),UnitySessionId.Selector(second));
            var plan=UnitySceneFleet.Run(root,request);
            Assert.AreEqual(1,(int)plan["affectedTransforms"]);
            Assert.AreEqual(3,(int)plan["targetMembers"]);
            Assert.AreEqual(UnitySessionId.Selector(first),(string)plan["fixedIds"][0]);
            var change=plan["changes"][0];
            Assert.AreEqual(5,(float)change["from"][0]);
            Assert.AreEqual(0.25f,(float)change["gap"]);
            Assert.AreEqual(5,second.position.x);
            UnityEditPreview.Apply(root,(string)plan["ticket"]);
            Assert.AreEqual((float)change["boundsMin"][0],b.GetComponent<Renderer>().bounds.min.x);
            Assert.AreEqual((float)change["boundsMax"][0],b.GetComponent<Renderer>().bounds.max.x);
            Undo.PerformUndo();
        }

        [Test]
        public void DeletedTargetInvalidatesTheEntireTicket()
        {
            var plan=UnitySceneFleet.Run(root,Layout());
            Object.DestroyImmediate(c.gameObject);
            Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,(string)plan["ticket"]));
            Assert.AreEqual(Vector3.zero,b.position);
        }

        private JObject WithBlockers()
        {
            var request=GuardedLayout();
            request.Remove("avoidIds");
            var query=JObject.Parse("{'action':'inventory','kind':'static','exactName':'Bin'}");
            query["revision"]=UnitySceneFleet.Run(root,query)["revision"];
            query.Remove("action");
            request["avoidQuery"]=query;
            request["skipObstacles"]=true;
            return request;
        }

        [Test]
        public void PinnedBlockersIncludeNewMembersAfterReplanning()
        {
            c.position=Vector3.right*2;
            var old=WithBlockers();
            var plan=UnitySceneFleet.Run(root,old);
            Assert.AreEqual(1,plan["obstacles"].Count());
            var added=Object.Instantiate(c,root.transform);
            added.name=c.name;
            added.position=Vector3.right*4;
            Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,(string)plan["ticket"]));
            Assert.AreEqual(Vector3.zero,b.position);
            Assert.Throws<InvalidOperationException>(()=>UnitySceneFleet.Run(root,old));
            plan=UnitySceneFleet.Run(root,WithBlockers());
            Assert.AreEqual(2,plan["obstacles"].Count());
            UnityEditPreview.Apply(root,(string)plan["ticket"]);
            Assert.AreEqual(5.5f,b.position.x);
            Assert.AreEqual(4,added.position.x);
            Undo.PerformUndo();
            Assert.AreEqual(Vector3.zero,b.position);
        }

        [Test]
        public void PinnedBlockersRejectMixedEmptyOrOverlappingSelections()
        {
            var request=WithBlockers();
            request["avoidIds"]=new JArray(UnitySessionId.Selector(c));
            Assert.Throws<ArgumentException>(()=>UnitySceneFleet.Run(root,request));
            request.Remove("avoidIds");
            request["avoidQuery"]=Cases()["query"];
            Assert.Throws<ArgumentException>(()=>UnitySceneFleet.Run(root,request));
            c.name="Storage";
            Assert.Throws<ArgumentException>(()=>UnitySceneFleet.Run(root,WithBlockers()));
        }

        [TestCase(true,false)]
        [TestCase(false,false)]
        [TestCase(true,true)]
        [TestCase(false,true)]
        public void ExternalLoadedSceneCannotDriveLayoutTargets(bool lod,bool afterPreview)
        {
            // Do not save or replace the developer's open scene to create a second hierarchy.
            var extra=UnityEditor.SceneManagement.EditorSceneManager.NewPreviewScene();
            var external=new GameObject("External");
            try
            {
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(root,extra);
                var ticket=afterPreview?(string)UnitySceneFleet.Run(root,Layout())["ticket"]:null;
                if (lod)
                {
                    var other=Object.Instantiate(b,external.transform);
                    external.AddComponent<LODGroup>().SetLODs(new[] {
                        new LOD(.5f,new Renderer[]{b.GetComponent<Renderer>()}),
                        new LOD(.1f,new Renderer[]{other.GetComponent<Renderer>()}) });
                }
                else external.AddComponent<SkinnedMeshRenderer>().bones=new[]{b};
                external.SetActive(false);
                var error=Assert.Throws<ArgumentException>(()=>
                {
                    if (afterPreview) UnityEditPreview.Apply(root,ticket);
                    else UnitySceneFleet.Run(root,Layout());
                });
                StringAssert.Contains(lod?"shape.scene.lod":"shape.scene.skin",error.Message);
                Assert.AreEqual(Vector3.zero,b.position);
                Assert.IsFalse(external.activeSelf);
            }
            finally
            {
                Object.DestroyImmediate(external);
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(root,UnityEngine.SceneManagement.SceneManager.GetActiveScene());
                UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(extra);
            }
        }

        private JObject Cases()
        {
            var filters=JObject.Parse("{'action':'inventory','kind':'static','name':'Case'}");
            filters["revision"]=UnitySceneFleet.Run(root,filters)["revision"];
            filters.Remove("action");
            return new JObject { ["action"]="layout",["query"]=filters,["axis"]="x",["gap"]=0.5 };
        }

        [Test]
        public void QueryOrdersByWorldCenterAndProtectsNonMatches()
        {
            a.position=Vector3.right*9;
            c.position=Vector3.up*8;
            var plan=UnitySceneFleet.Run(root,Cases());
            Assert.AreEqual(1,UnityEditPreview.Apply(root,(string)plan["ticket"]));
            Assert.AreEqual(Vector3.right*2,a.position);
            Assert.AreEqual(Vector3.zero,b.position);
            Assert.AreEqual(Vector3.up*8,c.position);
            Undo.PerformUndo();
            Assert.AreEqual(Vector3.right*9,a.position);
        }

        [Test]
        public void QueryRejectsMembershipChangesBeforePreviewAndApply()
        {
            var request=Cases();
            var plan=UnitySceneFleet.Run(root,request);
            c.name="Case3";
            Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,(string)plan["ticket"]));
            Assert.Throws<InvalidOperationException>(()=>UnitySceneFleet.Run(root,request));
            Assert.AreEqual(Vector3.zero,b.position);
        }

        [Test]
        public void QueryRejectsImplicitPassengersAndMissingRevision()
        {
            var request=Cases();
            request["query"]["revision"].Parent.Remove();
            Assert.Throws<ArgumentException>(()=>UnitySceneFleet.Run(root,request));
            c.SetParent(b);
            Assert.Throws<ArgumentException>(()=>UnitySceneFleet.Run(root,Cases()));
        }

        [Test]
        public void AutoGapProtectsFixedEndpointsAndChecksFreeSpace()
        {
            var request=Layout();
            request["gap"]="auto";
            c.position=Vector3.right*2;
            Assert.Throws<ArgumentException>(()=>UnitySceneFleet.Run(root,request));
            c.position=new Vector3(9,2,0);
            var old=UnitySceneFleet.Run(root,request);
            c.position+=Vector3.right;
            Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,(string)old["ticket"]));
            Assert.AreEqual(Vector3.zero,b.position);
            var plan=UnitySceneFleet.Run(root,request);
            Assert.AreEqual(1,UnityEditPreview.Apply(root,(string)plan["ticket"]));
            Assert.AreEqual(Vector3.right*5,b.position);
            Assert.AreEqual(Vector3.zero,a.position);
            Assert.AreEqual(new Vector3(10,2,0),c.position);
            Undo.PerformUndo();
            Assert.AreEqual(Vector3.zero,b.position);
            Assert.AreEqual(new Vector3(10,2,0),c.position);
        }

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

        private JObject Nearby()=>new JObject {
            ["action"]="inventory",["spatial"]=new JObject { ["referenceId"]=UnitySessionId.Selector(a) }
        };

        [Test]
        public void CombinesRoleEvidenceNameAndActivityWithSurfaceDistance()
        {
            a.name="Door";
            b.name=c.name="Chair";
            b.position=Vector3.right*3;
            c.position=Vector3.right*2.75f;
            var query=Nearby();
            query["kind"]="static";
            query["role"]="furniture";
            query["name"]="Chai";
            query["evidence"]="name";
            query["active"]=true;
            query["spatial"]["direction"]="right";
            var stamp=UnitySelectionStamp.Capture(root);
            var rows=UnitySceneFleet.Run(root,query)["rows"];
            Assert.AreEqual(2,rows.Count());
            // The larger box has a more distant pivot but a closer surface.
            Assert.AreEqual(UnitySessionId.Selector(b),(string)rows[0]["id"]);
            Assert.AreEqual(1.5f,(float)rows[0]["distance"],1e-5f);
            query["spatial"]["order"]="farthest";
            Assert.AreEqual(UnitySessionId.Selector(c),(string)UnitySceneFleet.Run(root,query)["rows"][0]["id"]);
            query["spatial"]["maxDistance"]=1.5;
            Assert.AreEqual(1,(int)UnitySceneFleet.Run(root,query)["matched"]);
            query["evidence"]="override";
            Assert.AreEqual(0,(int)UnitySceneFleet.Run(root,query)["matched"]);
            Assert.AreEqual(stamp,UnitySelectionStamp.Capture(root));
            query.Remove("spatial");
            query["active"]=false;
            query["evidence"]="name";
            c.gameObject.SetActive(false);
            Assert.AreEqual(UnitySessionId.Selector(c),(string)UnitySceneFleet.Run(root,query)["rows"][0]["id"]);
        }

        [TestCase("left",-1,0,0)]
        [TestCase("right",1,0,0)]
        [TestCase("above",0,1,0)]
        [TestCase("below",0,-1,0)]
        [TestCase("front",0,0,1)]
        [TestCase("behind",0,0,-1)]
        public void DirectionsUseSeparatedWorldBoxes(string direction,int x,int y,int z)
        {
            root.transform.rotation=Quaternion.Euler(0,90,0);
            c.position=new Vector3(x,y,z)*3;
            b.position=c.position*.1f; // center is on that side, bounds overlap
            var query=Nearby();
            query["spatial"]["direction"]=direction;
            var page=UnitySceneFleet.Run(root,query);
            Assert.AreEqual(1,(int)page["matched"]);
            Assert.AreEqual(UnitySessionId.Selector(c),(string)page["rows"][0]["id"]);
            Assert.AreEqual(2,(float)page["rows"][0]["distance"],1e-4f);
        }

        [TestCase("move")]
        [TestCase("bounds")]
        [TestCase("order")]
        [TestCase("anchor")]
        public void SpatialPagesPinReferenceBoundsAndOrder(string change)
        {
            b.position=Vector3.right*3.5f;
            c.position=Vector3.left*3;
            var query=Nearby();
            query["limit"]=1;
            var first=UnitySceneFleet.Run(root,query);
            Assert.AreEqual(UnitySessionId.Selector(b),(string)first["rows"][0]["id"]);
            query["offset"]=first["next"];
            Assert.Throws<ArgumentException>(()=>UnitySceneFleet.Run(root,query));
            query["revision"]=first["revision"];
            Assert.AreEqual(UnitySessionId.Selector(c),(string)UnitySceneFleet.Run(root,query)["rows"][0]["id"]);
            if (change=="move") a.position+=Vector3.forward;
            if (change=="bounds") b.GetComponent<Renderer>().bounds=new Bounds(b.position,Vector3.one);
            if (change=="order") query["spatial"]["order"]="farthest";
            if (change=="anchor") query["spatial"]["referenceId"]=UnitySessionId.Selector(c);
            Assert.Throws<InvalidOperationException>(()=>UnitySceneFleet.Run(root,query));
        }

        [Test]
        public void RejectsAmbiguousNamesOutsideSelectionAndInvalidSpatialFields()
        {
            var query=Nearby();
            void Reject()=>Assert.Throws<ArgumentException>(()=>UnitySceneFleet.Run(root,query));
            query["spatial"]["referenceId"]="Case1";
            Reject();
            query=Nearby();
            Assert.Throws<ArgumentException>(()=>UnitySceneFleet.Run(b.gameObject,query));
            query["spatial"]["direction"]="east";
            Reject();
            query=Nearby();
            query["spatial"]["maxDistance"]=-1;
            Reject();
            query=Nearby();
            query["active"]=0;
            Reject();
            query=Nearby();
            a.GetComponent<MeshRenderer>().enabled=false;
            Reject();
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

        [TestCase(false)]
        [TestCase(true)]
        public void RejectsExternalFollowerAtPreviewAndAtApproval(bool late)
        {
            var extra=UnityEditor.SceneManagement.EditorSceneManager.NewPreviewScene();
            try
            {
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(root,extra);
                var outside=new GameObject("Follower");
                try
                {
                    var ticket=late ? (string)UnitySceneFleet.Run(root,Layout())["ticket"] : null;
                    var driver=outside.AddComponent<UnityEngine.Animations.PositionConstraint>();
                    driver.AddSource(new UnityEngine.Animations.ConstraintSource { sourceTransform=b,weight=1 });
                    driver.weight=1;
                    driver.constraintActive=true;
                    var error=Assert.Throws<ArgumentException>(()=>
                    {
                        if (late) UnityEditPreview.Apply(root,ticket);
                        else UnitySceneFleet.Run(root,Layout());
                    });
                    StringAssert.Contains("shape.scene.constraint",error.Message);
                    Assert.AreEqual(Vector3.zero,b.position);
                    driver.constraintActive=false;
                    Assert.IsNotNull(UnitySceneFleet.Run(root,Layout())["ticket"]);
                }
                finally { Object.DestroyImmediate(outside); }
            }
            finally { UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(extra); }
        }

        [Test]
        public void LayoutUndoKeepsPendingPrefabChildValues()
        {
            var folder=AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets","LayoutUndo"));
            try
            {
                var seed=new GameObject("Bundle");
                seed.transform.SetParent(root.transform,false);
                b.SetParent(seed.transform,false);
                var asset=PrefabUtility.SaveAsPrefabAsset(seed,folder+"/Bundle.prefab");
                Object.DestroyImmediate(seed);
                b=((GameObject)PrefabUtility.InstantiatePrefab(asset)).transform;
                b.SetParent(root.transform,false);
                b.position=Vector3.right*6;
                var child=b.GetChild(0);
                child.localRotation=Quaternion.Euler(0,20,0);
                child.GetComponent<Collider>().enabled=false;
                var before=UnitySelectionStamp.Capture(root);
                var plan=UnitySceneFleet.Run(root,Layout());
                UnityEditPreview.Apply(root,(string)plan["ticket"]);
                var after=UnitySelectionStamp.Capture(root);
                Assert.AreNotEqual(before,after);
                Undo.PerformUndo();
                Assert.AreEqual(before,UnitySelectionStamp.Capture(root));
                Assert.IsFalse(child.GetComponent<Collider>().enabled);
                Undo.PerformRedo();
                Assert.AreEqual(after,UnitySelectionStamp.Capture(root));
            }
            finally
            {
                if (b) Object.DestroyImmediate(b.gameObject);
                AssetDatabase.DeleteAsset(folder);
            }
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
        public void RejectsUnrepresentableSpacingBeforeStagingButAllowsExactLargeCoordinates()
        {
            a.position=Vector3.right*5000;
            b.position=Vector3.right*5010;
            c.position=Vector3.right*5020;
            var request=Layout();
            request["gap"]=.3502f;
            StringAssert.Contains("shape.scene.precision",Assert.Throws<ArgumentException>(()=>
                UnitySceneFleet.Run(root,request)).Message);
            Assert.AreEqual(5010,b.position.x);
            request["gap"]=.25f;
            var plan=UnitySceneFleet.Run(root,request);
            UnityEditPreview.Apply(root,(string)plan["ticket"]);
            Assert.AreEqual(5001.75f,b.position.x);
            Undo.PerformUndo();
        }

        [Test]
        public void RecenteredParentRestoresLayoutWithTheSameWorldPositions()
        {
            root.transform.rotation=Quaternion.Euler(0,29,0);
            root.transform.localScale=new Vector3(2,1,.5f);
            var nodes=new[]{a,b,c};
            var center=Vector3.right*5000;
            var local=new[]{Vector3.zero,Vector3.right*3,Vector3.right*6};
            for (int i=0;i<nodes.Length;i++) nodes[i].position=center+local[i];
            var positions=nodes.Select(node=>node.position).ToArray();
            StringAssert.Contains("shape.scene.precision",Assert.Throws<ArgumentException>(()=>
                UnitySceneFleet.Run(root,Layout())).Message);
            root.transform.position=center;
            for (int i=0;i<nodes.Length;i++) nodes[i].position=positions[i];
            var plan=UnitySceneFleet.Run(root,Layout());
            UnityEditPreview.Apply(root,(string)plan["ticket"]);
            for (int i=1;i<nodes.Length;i++)
                Assert.AreEqual(.25f,nodes[i].GetComponent<Renderer>().bounds.min.x-
                    nodes[i-1].GetComponent<Renderer>().bounds.max.x,.0001f);
            Undo.PerformUndo();
            for (int i=0;i<nodes.Length;i++) Assert.AreEqual(positions[i].x,nodes[i].position.x,.001f);
        }

        [Test]
        public void DistantRotatedParentCannotIssueAnUnrepresentablePosition()
        {
            root.transform.rotation=Quaternion.Euler(0,29,0);
            root.transform.localScale=new Vector3(2,1,.5f);
            a.position=Vector3.right*5000;
            b.position=Vector3.right*5008;
            c.position=Vector3.right*5003;
            var request=GuardedLayout();
            request["skipObstacles"]=true;
            var start=b.position;
            int refused=0;
            for (int i=0;i<10;i++)
            {
                request["clearance"]=.1f+i*.001f;
                JObject plan;
                try { plan=UnitySceneFleet.Run(root,request); }
                catch (ArgumentException e)
                {
                    StringAssert.Contains("shape.scene.precision",e.Message);
                    refused++;
                    continue;
                }
                UnityEditPreview.Apply(root,(string)plan["ticket"]);
                Undo.PerformUndo();
                Assert.AreEqual(start,b.position);
            }
            Assert.Greater(refused,0);
        }

        [TestCase(0f)]
        [TestCase(40f)]
        [TestCase(5000f)]
        public void RotatedParentKeepsFractionalObstacleClearance(float origin)
        {
            root.transform.rotation=Quaternion.Euler(0,29,0);
            root.transform.localScale=new Vector3(2,1,.5f);
            root.transform.position=Vector3.right*origin;
            a.position=Vector3.right*origin;
            b.position=Vector3.right*(origin+8);
            c.position=Vector3.right*(origin+3);
            var request=GuardedLayout();
            request["skipObstacles"]=true;
            var start=b.position;
            for (int i=0;i<10;i++)
            {
                float clearance=.1f+i*.001f;
                request["clearance"]=clearance;
                var plan=UnitySceneFleet.Run(root,request);
                UnityEditPreview.Apply(root,(string)plan["ticket"]);
                float distance=b.GetComponent<Renderer>().bounds.min.x-c.GetComponent<Renderer>().bounds.max.x;
                Assert.GreaterOrEqual(distance,clearance);
                Assert.Less(distance-clearance,origin>=5000f ? .001f : .0001f);
                Undo.PerformUndo();
                Assert.AreEqual(start,b.position);
            }
        }

        [Test]
        public void AdvancesPastChainedObstaclesInReverseOrderWithinTravelLimit()
        {
            c.position=Vector3.right*2;
            var other=Object.Instantiate(c,root.transform);
            other.position=Vector3.right*5;
            var request=GuardedLayout();
            ((JArray)request["avoidIds"]).AddFirst(UnitySessionId.Selector(other));
            request["skipObstacles"]=true;
            request["clearance"]=0.5;
            request["maxDistance"]=6;
            Assert.Throws<ArgumentException>(()=>UnitySceneFleet.Run(root,request));
            Assert.AreEqual(Vector3.zero,b.position);
            request["maxDistance"]=7;
            var plan=UnitySceneFleet.Run(root,request);
            Assert.AreEqual(1,UnityEditPreview.Apply(root,(string)plan["ticket"]));
            Assert.AreEqual(Vector3.right*7,b.position);
            Assert.AreEqual(Vector3.right*5,other.position);
            Undo.PerformUndo();
            Assert.AreEqual(Vector3.zero,b.position);
        }

        [Test]
        public void CannotSkipPastFixedEndpoint()
        {
            var request=Layout();
            request["gap"]="auto";
            request["skipObstacles"]=true;
            request["avoidIds"]=new JArray(UnitySessionId.Selector(Object.Instantiate(c,root.transform)));
            c.position=Vector3.right*10;
            StringAssert.Contains("skipObstacles",Assert.Throws<ArgumentException>(()=>UnitySceneFleet.Run(root,request)).Message);
        }

        private JObject GuardedLayout()
        {
            var request=Layout();
            request["ids"][2].Remove();
            request["avoidIds"]=new JArray(UnitySessionId.Selector(c));
            return request;
        }

        [TestCase(0f,0f,0f)]       // Fixed first box.
        [TestCase(1.75f,0f,0f)]    // Second box contains the obstacle after spacing.
        [TestCase(1.75f,1.75f,0f)] // Only the transverse alignment introduces the collision.
        [TestCase(3.5f,0f,0.3f)]   // No overlap, but only 0.25 units of clearance.
        public void ChecksFirstAndFinalAlignedBoxesBeforeIssuingTicket(float x,float y,float clearance)
        {
            c.position=new Vector3(x,y,0);
            var request=GuardedLayout();
            request["align"]=JObject.Parse("{'y':'min'}");
            if (clearance>0) request["clearance"]=clearance;
            var error=Assert.Throws<ArgumentException>(()=>UnitySceneFleet.Run(root,request));
            StringAssert.Contains("shape.scene.clearance",error.Message);
            Assert.AreEqual(Vector3.zero,b.position);
            Assert.AreEqual(new Vector3(x,y,0),c.position);
        }

        [TestCase(3.25f,0f,0f)]     // Face contact.
        [TestCase(3.55f,1.9f,0.5f)] // Diagonal clearance across gaps of 0.3 and 0.4.
        public void AcceptsExactClearanceAndKeepsObstacleReadOnly(float x,float y,float clearance)
        {
            c.position=new Vector3(x,y,0);
            var before=UnitySelectionStamp.Capture(c.gameObject);
            var request=GuardedLayout();
            request["clearance"]=clearance;
            var plan=UnitySceneFleet.Run(root,request);
            Assert.AreEqual(1,(int)plan["affectedTransforms"]);
            Assert.AreEqual(1,((JArray)plan["changes"]).Count);
            Assert.AreEqual(1,UnityEditPreview.Apply(root,(string)plan["ticket"]));
            Assert.AreEqual(1.75f,b.position.x);
            Assert.AreEqual(before,UnitySelectionStamp.Capture(c.gameObject));
            Undo.PerformUndo();
            Assert.AreEqual(Vector3.zero,b.position);
            Assert.AreEqual(before,UnitySelectionStamp.Capture(c.gameObject));
        }

        [Test]
        public void RejectsObstacleMovedIntoDestinationAfterPreview()
        {
            c.position=Vector3.right*4;
            var plan=UnitySceneFleet.Run(root,GuardedLayout());
            c.position=Vector3.right*1.75f;
            Assert.Throws<InvalidOperationException>(()=>UnityEditPreview.Apply(root,(string)plan["ticket"]));
            Assert.AreEqual(Vector3.zero,b.position);
            Assert.AreEqual(Vector3.right*1.75f,c.position);
        }

        [Test]
        public void RollsBackWhenActualBoundsDoNotClearObstacle()
        {
            b.position=c.position=Vector3.right*4;
            // The predicted destination clears C, but this custom world box will not move with B.
            b.GetComponent<Renderer>().bounds=new Bounds(b.position,Vector3.one*2);
            var plan=UnitySceneFleet.Run(root,GuardedLayout());
            var error=Assert.Throws<ArgumentException>(()=>UnityEditPreview.Apply(root,(string)plan["ticket"]));
            StringAssert.Contains("shape.scene.clearance",error.Message);
            Assert.AreEqual(Vector3.right*4,b.position);
            Assert.AreEqual(Vector3.right*4,c.position);
        }

        [Test]
        public void ObstaclesMustBeDisjointAndInsideSelection()
        {
            var request=GuardedLayout();
            void Reject(string code) => StringAssert.Contains(code,
                Assert.Throws<ArgumentException>(()=>UnitySceneFleet.Run(root,request)).Message);
            string bin=UnitySessionId.Selector(c);
            request["avoidIds"]=new JArray(bin,bin);
            Reject("shape.scene.overlap");
            request["avoidIds"]=new JArray(UnitySessionId.Selector(b));
            Reject("shape.scene.overlap");
            request["avoidIds"]=new JArray(bin);
            c.SetParent(b);
            Reject("shape.scene.overlap");
            c.SetParent(root.transform);
            b.SetParent(c);
            Reject("shape.scene.overlap");
            b.SetParent(root.transform);
            c.SetParent(null);
            try { Reject("shape.target.missing"); }
            finally { c.SetParent(root.transform); }
        }

        [Test]
        public void RejectsMalformedObstacleAndClearanceOptions()
        {
            c.position=Vector3.right*4;
            var request=GuardedLayout();
            foreach (var value in new[]{"null","-1","10001","'0.2'","true"})
            {
                request["clearance"]=JToken.Parse(value);
                Assert.Throws<ArgumentException>(()=>UnitySceneFleet.Run(root,request));
            }
            request["clearance"]=0.1;
            request.Remove("avoidIds");
            Assert.Throws<ArgumentException>(()=>UnitySceneFleet.Run(root,request));
            foreach (var value in new[]{"null","{}","[]","[42]","[' ']"})
            {
                request["avoidIds"]=JToken.Parse(value);
                Assert.Throws<ArgumentException>(()=>UnitySceneFleet.Run(root,request));
            }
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
