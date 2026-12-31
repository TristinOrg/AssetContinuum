using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Text;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class BobTests
    {
        private static GameObject Created(JToken id)
        {
#if UNITY_6000_5_OR_NEWER
            return (GameObject)EditorUtility.EntityIdToObject(EntityId.FromULong((ulong)id));
#else
            return (GameObject)EditorUtility.InstanceIDToObject((int)id);
#endif
        }

        [Test]
        public void UnavailableToolNeverFallsBackToAProjectExecutable()
        {
            string prior=Environment.GetEnvironmentVariable("SCENEREPLAY_BOB");
            try
            {
                Environment.SetEnvironmentVariable("SCENEREPLAY_BOB","Assets/bob.exe");
                var error=Assert.Throws<FileNotFoundException>(()=>UnityModelAgent.Run(null,"{\"mode\":\"bob\",\"action\":\"capabilities\"}"));
                Assert.AreEqual("shape.bob.unavailable",SceneReplayAutomationBridge.DescribeFailure(error).Code);
                Assert.Throws<ArgumentException>(()=>UnityBob.Run(null,new JObject {["action"]="inspect"}));
            }
            finally { Environment.SetEnvironmentVariable("SCENEREPLAY_BOB",prior); }
        }

        [Test]
        public void PostWriteFailureRestoresOriginalReferencesAndRevision()
        {
            BobGeometry Pair(int width)=>new BobGeometry(Encoding.ASCII.GetBytes(
                $"o left\nv 0 0 0\nv {width} 0 0\nv 0 1 0\nf 1 2 3\n"+
                $"o right\nv 0 0 1\nv {width} 0 1\nv 0 1 1\nf 4 5 6\n"),null);
            var allowed=new HashSet<string>{"left","right"};
            Undo.IncrementCurrentGroup();
            int group=Undo.GetCurrentGroup();
            try
            {
                using var source=new BobAssembly(Pair(1),new JObject {["source"]="pair"},null,allowed,null);
                source.Rebase(null);
                var root=source.Apply(null);
                var binding=root.GetComponent<GeneratedModelBinding>();
                string revision=binding.revision;
                var original=binding.parts.Select(f=>f.sharedMesh).ToArray();
                var before=BobAssembly.Guard(binding,source.Revision);
                using var next=new BobAssembly(Pair(2),new JObject {["source"]="pair"},source.Revision,allowed,binding);
                next.Rebase(source.Revision);
                Assert.AreEqual(2,next.Changes.Count);
                // Fail the final guard, after both mesh references and the serialized revision were written.
                next.Revision["meshes"]["right"]="unexpected";
                Assert.Throws<InvalidOperationException>(()=>next.Apply(binding));
                Assert.AreEqual(revision,binding.revision);
                CollectionAssert.AreEqual(original,binding.parts.Select(f=>f.sharedMesh));
                Assert.AreEqual(before,BobAssembly.Guard(binding,source.Revision));
            }
            finally { Undo.RevertAllDownToGroup(group); }
        }

        [Test]
        public void ReplayLiteralsPreserveTheExactCliValue()
        {
            var parameters=new JObject {["offset"]=-.004f};
            string literal=(string)BobCli.Literals(parameters)["offset"];
            Assert.AreEqual((double)(-.004f),double.Parse(literal,System.Globalization.CultureInfo.InvariantCulture));
            Assert.AreNotEqual("-0.004",literal);
        }

        [TestCase(11,0.01,"color")]
        [TestCase(8,0.05,"contrast")]
        [TestCase(8,0.01,null)]
        public void BetterAverageCannotConcealDetailLoss(double rgb,double edge,string reason)
        {
            var before=JObject.Parse("{'detail':{'rgbMae255':10,'edgeContrastMae':0.03,'score':0.8}}");
            var after=JObject.Parse("{'detail':{'score':0.9}}");
            after["detail"]["rgbMae255"]=rgb;
            after["detail"]["edgeContrastMae"]=edge;
            Assert.AreEqual(reason,BobDetail.Regression(before,after));
        }

        [TestCase(0)]
        [TestCase(121)]
        public void InvalidProcessBudgetFailsBeforeLaunch(int timeout)
        {
            Assert.Throws<ArgumentException>(()=>UnityBob.Run(null,new JObject{["timeout"]=timeout}));
        }

        // Same front outline at every offset. A silhouette-only search would stop immediately.
        static void CheckInterior(string directory)
        {
            File.WriteAllText(Path.Combine(directory,"panel.pipe"),
                "shift = -0.15\ncase__ffffff__body = box(1.0,0.3,1.0)\n"+
                "case__000000__switch = box(0.14,0.05,0.2,at=(shift,-0.175,0))\n");
            File.WriteAllText(Path.Combine(directory,"panel.json"),
                "{'parameters':{'shift':{'min':-0.15,'max':0.15,'step':0.05,'default':-0.15,'objects':['case__000000__switch']}}}");
            var request=JObject.Parse("{'action':'preview','recipe':'panel','values':{'shift':0.1}}");
            request["ticket"]=UnityBob.Run(null,request)["ticket"];
            request["action"]="apply";
            var panel=Created(UnityBob.Run(null,request)["instanceId"]);
            var reference=UnityVisualReference.Run(panel,new JObject { ["action"]="capture" })["reference"];
            var image=new Texture2D(160,160,TextureFormat.RGB24,false);
            try
            {
                float span=(float)reference["span"];
                for (int x=0;x<160;x++)
                for (int y=0;y<160;y++)
                    image.SetPixel(x,y,Mathf.Abs((x+.5f-80)*span/160-.1f)<.07f &&
                        Mathf.Abs((y+.5f-80)*span/160)<.1f ? Color.black:Color.white);
                var search=JObject.Parse("{'action':'preview','recipe':'panel','search':true,'holdout':'top',"+
                    "'budget':18,'detail':{'view':'front','rect':[0.32,0.32,0.68,0.68]}}");
                search["reference"]=reference;
                search["detail"]["png"]=Convert.ToBase64String(image.EncodeToPNG());
                var report=UnityBob.Run(null,search);
                Assert.AreEqual(1,(float)report["initial"]["meanIoU"]);
                Assert.Greater((float)report["initial"]["detail"]["rgbMae255"],20);
                Assert.AreEqual(0,(float)report["training"]["detail"]["rgbMae255"]);
                Assert.AreEqual(0,(float)report["training"]["detail"]["edgeContrastMae"]);
                Assert.IsTrue((bool)report["holdout"]["passed"]);
                search["detail"]["view"]="top";
                Assert.Throws<ArgumentException>(()=>UnityBob.Run(null,search));
            }
            finally { Object.DestroyImmediate(image); }
        }

        // Explicit local opt-in; the default suite has no dependency on a CLI or sample directory.
        [Test]
        public void RecipeBoundaryAndOptionalLocalRoundTrip()
        {
            string cli=Environment.GetEnvironmentVariable("SCENEREPLAY_TEST_BOB");
            if (string.IsNullOrEmpty(cli))
            {
                Assert.Throws<ArgumentException>(()=>UnityBob.Run(null,new JObject {["action"]="inspect"}));
                return;
            }
            string prior=Environment.GetEnvironmentVariable("SCENEREPLAY_BOB");
            string recipes=Environment.GetEnvironmentVariable("SCENEREPLAY_BOB_RECIPES");
            string dir=Path.Combine(Path.GetTempPath(),"sr-test-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            GameObject root=null;
            Undo.IncrementCurrentGroup();
            int group=Undo.GetCurrentGroup();
            try
            {
                Environment.SetEnvironmentVariable("SCENEREPLAY_BOB",cli);
                Environment.SetEnvironmentVariable("SCENEREPLAY_BOB_RECIPES",dir);
                string pipe=Path.Combine(dir,"unit.pipe");
                File.WriteAllText(pipe,"width = 1.0\nbase__ff0000__1 = box(width,2,3)\ncap = box(1,2,0.1,at=(0,0,1.6))\n");
                File.WriteAllText(Path.Combine(dir,"unit.json"),
                    "{'parameters':{'width':{'min':0.5,'max':2,'step':0.25,'default':1,'objects':['base__ff0000__1']}}}");
                var r=JObject.Parse("{'mode':'bob','action':'preview','recipe':'unit'}");
                Assert.Throws<OperationCanceledException>(()=>UnityBob.Run(null,r,new CancellationToken(true)));
                Assert.Throws<ArgumentException>(()=>UnityBob.Run(null,JObject.Parse("{'action':'preview','recipe':'../unit'}")));
                var p=UnityBob.Run(null,r);
                Assert.AreEqual(24,(int)p["revision"]["triangles"]);
                r["ticket"]=p["ticket"];r["action"]="apply";
                root=Created(UnityBob.Run(null,r)["instanceId"]);
                var f=root.transform.Find("base").GetComponent<MeshFilter>();
                Assert.AreEqual(new Vector3(1,3,2),f.sharedMesh.bounds.size);
                Assert.AreEqual(new Color32(255,0,0,255),f.sharedMesh.colors32[0]);
                Assert.Greater(Vector3.Dot(f.sharedMesh.vertices[0],f.sharedMesh.normals[0]),0);
                var target=UnityVisualReference.Run(root,new JObject{["action"]="capture"});
                var fit=JObject.Parse("{'action':'preview','recipe':'unit','search':true,'holdout':'right','budget':7}");
                fit["reference"]=target["reference"];
                var original=f.sharedMesh;
                var pending=JObject.Parse("{'action':'preview','values':{'width':1.1}}");
                var oldTicket=UnityBob.Run(root,pending)["ticket"];
                var cancel=new JObject {["action"]="cancel",["ticket"]=oldTicket};
                Assert.IsTrue((bool)UnityBob.Run(root,cancel)["cancelled"]);
                Assert.Throws<InvalidOperationException>(()=>UnityBob.Run(root,cancel));
                cancel["ticket"]=UnityBob.Run(root,pending)["ticket"];
                Assert.Throws<ArgumentException>(()=>UnityEditPreview.Preview(root,"{}"));
                Assert.Throws<InvalidOperationException>(()=>UnityBob.Run(root,cancel));
                pending["ticket"]=UnityBob.Run(root,pending)["ticket"];
                pending["action"]="apply";
                var paint=f.GetComponent<MeshRenderer>().sharedMaterial;
                var priorColor=paint.color;
                paint.color=Color.green;
                Assert.Throws<InvalidOperationException>(()=>UnityBob.Run(root,pending));
                paint.color=priorColor;
                Assert.Throws<InvalidOperationException>(()=>UnityBob.Run(root,pending));
                Assert.AreSame(original,f.sharedMesh);
                r["action"]="preview";r["values"]=new JObject{["width"]=1.5f};
                r["locked"]=new JArray("base");
                Assert.Throws<InvalidOperationException>(()=>UnityBob.Run(root,r));
                r.Remove("locked");
                p=UnityBob.Run(root,r);
                Assert.AreEqual(1,p["changed"].Count());
                Assert.AreSame(original,f.sharedMesh);
                r["ticket"]=p["ticket"];r["action"]="apply";
                File.AppendAllText(pipe,"# stale\n");
                Assert.Throws<InvalidOperationException>(()=>UnityBob.Run(root,r));
                Assert.AreSame(original,f.sharedMesh);
                r["action"]="preview";
                r["ticket"]=UnityBob.Run(root,r)["ticket"];r["action"]="apply";
                UnityBob.Run(root,r);
                Assert.AreEqual(1.5f,f.sharedMesh.bounds.size.x);
                var search=UnityBob.Run(root,fit);
                Assert.IsTrue((bool)search["holdout"]["passed"]);
                Assert.Greater((float)search["training"]["score"],(float)search["initial"]["score"]);
                var back=(JObject)fit.DeepClone();
                back["holdout"]="back";
                back["reference"]["views"]["back"]=back["reference"]["views"]["front"].DeepClone();
                var fixedMasks=back.DeepClone();
                Assert.IsTrue((bool)UnityBob.Run(root,back)["holdout"]["passed"]);
                Assert.IsTrue(JToken.DeepEquals(fixedMasks,back));
                Assert.AreEqual(1,(float)search["revision"]["values"]["width"]);
                Assert.AreEqual(1.5f,f.sharedMesh.bounds.size.x);
                Undo.PerformUndo();
                Assert.AreSame(original,f.sharedMesh);
                CheckInterior(dir);
                // The upstream author reordered existing elements and later added a new part.
                // A local width request may update its own element but must not import the addition.
                string reordered="width = 1.0\ncap = box(1,2,0.1,at=(0,0,1.6))\nbase__ff0000__1 = box(width,2,3)\n";
                File.WriteAllText(pipe,reordered);
                var local=JObject.Parse("{'action':'preview','target':'base','change':{'amount':5,'unit':'%'}}");
                var delta=UnityBob.Run(root,local);
                CollectionAssert.AreEqual(new[]{"base__ff0000__1"},delta["changed"].Values<string>());
                var defPath=Path.Combine(dir,"unit.json");
                var def=JObject.Parse(File.ReadAllText(defPath));
                def["additions"]=new JArray("rail");
                File.WriteAllText(defPath,def.ToString());
                File.AppendAllText(pipe,"rail = box(0.2,0.2,1,at=(2,0,0))\n");
                var conflict=Assert.Throws<InvalidOperationException>(()=>UnityBob.Run(root,local));
                StringAssert.Contains("rail",conflict.Message);
                var refresh=UnityBob.Run(root,new JObject {["action"]="preview"});
                CollectionAssert.AreEqual(new[]{"rail"},refresh["changed"].Values<string>());
                File.WriteAllText(pipe,"width = 1.0\nbase__ff0000__1 = box(width,2,3)\n");
                Assert.Throws<InvalidOperationException>(()=>UnityBob.Run(root,local));
                Assert.AreSame(original,f.sharedMesh);
                Assert.AreEqual(2,root.transform.childCount);
                original.uv=new Vector2[original.vertexCount];
                Assert.Throws<InvalidOperationException>(()=>UnityBob.Run(root,new JObject{["action"]="inspect"}));
            }
            finally
            {
                Environment.SetEnvironmentVariable("SCENEREPLAY_BOB",prior);
                Environment.SetEnvironmentVariable("SCENEREPLAY_BOB_RECIPES",recipes);
                Undo.RevertAllDownToGroup(group);
                if (root) Object.DestroyImmediate(root);
                Directory.Delete(dir,true);
            }
        }
    }
}
