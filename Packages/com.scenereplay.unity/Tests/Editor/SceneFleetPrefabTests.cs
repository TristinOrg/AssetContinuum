using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Tests
{
    public sealed class SceneFleetPrefabTests
    {
        [Test]
        public void MaterialSelectionUsesAssetIdentityAndRechecksMembershipAtCommit()
        {
            var root=new GameObject("Set");
            string folder=AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets","FleetMaterials"));
            try
            {
                var shader=Shader.Find("Standard");
                var chosen=new Material(shader);
                var decoy=new Material(shader);
                AssetDatabase.CreateAsset(chosen,folder+"/Chosen.mat");
                AssetDatabase.CreateAsset(decoy,folder+"/Decoy.mat");
                decoy.name=chosen.name;
                Renderer Add(float x,Material material)
                {
                    var part=GameObject.CreatePrimitive(PrimitiveType.Cube);
                    part.transform.SetParent(root.transform,false);
                    part.transform.position=Vector3.right*x;
                    var r=part.GetComponent<Renderer>();
                    r.sharedMaterial=material;
                    return r;
                }
                var first=Add(0,chosen);
                var neighbor=Add(2,decoy);
                var last=Add(6,chosen);
                var request=JObject.Parse("{'action':'inventory','kind':'static','name':'Cube'}");
                var all=UnitySceneFleet.Run(root,request);
                Assert.AreEqual(3,(int)all["matched"]);
                request["materialId"]="unknown";
                Assert.Throws<System.ArgumentException>(()=>UnitySceneFleet.Run(root,request));
                request["materialId"]=all["rows"][0]["materialIds"][0];
                request["expectedCount"]=2;
                var result=UnitySceneFleet.Run(root,request);
                Assert.AreEqual(2,(int)result["matched"]);
                request.Remove("action");
                request["revision"]=result["revision"];
                var edit=new JObject { ["action"]="layout",["axis"]="x",["query"]=request,["gap"]=2 };
                var plan=UnitySceneFleet.Run(root,edit);
                neighbor.sharedMaterial=chosen;
                Assert.Throws<System.InvalidOperationException>(()=>UnityEditPreview.Apply(root,(string)plan["ticket"]));
                Assert.AreEqual(6,last.transform.position.x);
                request["action"]="inventory";
                request.Remove("revision");
                Assert.Throws<System.InvalidOperationException>(()=>UnitySceneFleet.Run(root,request));
                neighbor.sharedMaterial=decoy;
                request["revision"]=UnitySceneFleet.Run(root,request)["revision"];
                request.Remove("action");
                edit["query"]=request;
                plan=UnitySceneFleet.Run(root,edit);
                UnityEditPreview.Apply(root,(string)plan["ticket"]);
                Assert.AreEqual(3,last.transform.position.x);
                Assert.AreEqual(2,neighbor.transform.position.x);
                Assert.AreEqual(0,first.transform.position.x);
                Undo.PerformUndo();
                Assert.AreEqual(6,last.transform.position.x);
            }
            finally { Object.DestroyImmediate(root); AssetDatabase.DeleteAsset(folder); }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void LayoutUndoPreservesExistingInstanceScale(bool recorded)
        {
            string path=AssetDatabase.GenerateUniqueAssetPath("Assets/SceneReplayLayout.prefab");
            var root=new GameObject("Layout");
            try
            {
                var anchor=GameObject.CreatePrimitive(PrimitiveType.Cube);
                anchor.transform.SetParent(root.transform,false);
                var asset=PrefabUtility.SaveAsPrefabAsset(anchor,path);
                Assert.IsNotNull(asset);
                Transform Instance()=>((GameObject)PrefabUtility.InstantiatePrefab(asset,root.transform)).transform;
                var seat=Instance();
                var other=Instance();
                other.position=new Vector3(6,0,0);
                other.localScale=Vector3.one*0.5f;

                var position=new Vector3(-3,1,2);
                var scale=new Vector3(1.5f,0.75f,1.25f);
                seat.position=position;
                seat.localScale=scale;
                if (recorded) PrefabUtility.RecordPrefabInstancePropertyModifications(seat);

                void CheckState(Vector3 expected)
                {
                    Assert.AreEqual(expected,seat.position);
                    Assert.AreEqual(scale,seat.localScale);
                    Assert.AreEqual(Vector3.zero,anchor.transform.position);
                    Assert.AreEqual(Vector3.one,anchor.transform.localScale);
                    Assert.AreEqual(new Vector3(6,0,0),other.position);
                    Assert.AreEqual(Vector3.one*0.5f,other.localScale);
                    Assert.AreEqual(Vector3.zero,asset.transform.localPosition);
                    Assert.AreEqual(Vector3.one,asset.transform.localScale);
                }

                var plan=UnitySceneFleet.Run(root,new JObject {
                    ["action"]="layout",["axis"]="x",["gap"]=0.25f,
                    ["ids"]=new JArray(UnitySessionId.Selector(anchor.transform),UnitySessionId.Selector(seat))
                });
                CheckState(position);
                Assert.AreEqual(1,UnityEditPreview.Apply(root,(string)plan["ticket"]));
                CheckState(new Vector3(1.5f,1,2));
                Undo.PerformUndo();
                CheckState(position);
            }
            finally
            {
                Object.DestroyImmediate(root);
                AssetDatabase.DeleteAsset(path);
            }
        }
    }
}
