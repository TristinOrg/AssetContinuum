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
