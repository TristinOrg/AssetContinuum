using System;
using System.Linq;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Object = UnityEngine.Object;

// Run only inside the disposable project prepared by test_body_transfer.py.
public static class BodyTransferTrial
{
    const string Source = "Assets/Source.prefab";
    const string Variant = "Assets/Variant.prefab";

    static string Arg(string key)
    {
        var args = Environment.GetCommandLineArgs();
        int index = Array.IndexOf(args, key);
        if (index < 0 || index + 1 >= args.Length) throw new ArgumentException(key);
        return args[index + 1];
    }

    static SkinnedMeshRenderer Skin(GameObject root, string key)
    {
        string name = Arg(key);
        var matches = root.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(s => s.name == name).ToArray();
        if (matches.Length != 1 || !matches[0].sharedMesh)
            throw new InvalidOperationException($"Expected one {name} mesh, found {matches.Length}.");
        return matches[0];
    }

    static GameObject Import(string path)
    {
        var importer = (ModelImporter)AssetImporter.GetAtPath(path);
        importer.isReadable = true;
        importer.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<GameObject>(path);
    }

    public static void Save()
    {
        var original = Import("Assets/Original.fbx");
        var reduced = Skin(Import("Assets/Candidate.fbx"), "-srBody").sharedMesh;
        var actor = (GameObject)PrefabUtility.InstantiatePrefab(original);
        var face = Skin(actor, "-srFace");
        var channel = Arg("-srChannel");
        if (face.sharedMesh.GetBlendShapeIndex(channel) < 0)
            throw new InvalidOperationException("Missing face channel " + channel);
        var animator = actor.GetComponent<Animator>();
        if (!animator) animator = actor.AddComponent<Animator>();
        var clip = new AnimationClip();
        AssetDatabase.CreateAsset(clip, "Assets/Drive.anim");
        var path = AnimationUtility.CalculateTransformPath(face.transform, actor.transform);
        AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(path, typeof(SkinnedMeshRenderer),
            "blendShape." + channel), AnimationCurve.Linear(0, 10, 1, 40));
        animator.runtimeAnimatorController =
            AnimatorController.CreateAnimatorControllerAtPathWithClip("Assets/Drive.controller", clip);
        PrefabUtility.RecordPrefabInstancePropertyModifications(animator);
        var source = PrefabUtility.SaveAsPrefabAsset(actor, Source);
        Object.DestroyImmediate(actor);
        actor = (GameObject)PrefabUtility.InstantiatePrefab(source);
        var body = Skin(actor, "-srBody");
        if (reduced.vertexCount >= body.sharedMesh.vertexCount)
            throw new InvalidOperationException("Candidate body vertex count did not decrease.");
        body.sharedMesh = reduced;
        PrefabUtility.RecordPrefabInstancePropertyModifications(body);
        PrefabUtility.SaveAsPrefabAsset(actor, Variant);
        Object.DestroyImmediate(actor);
        AssetDatabase.SaveAssets();
        Verify();
        Debug.Log("BODY_PASS Save");
    }

    public static void Restore()
    {
        Verify();
        Debug.Log("BODY_PASS Restore");
    }

    static void Verify()
    {
        var source = AssetDatabase.LoadAssetAtPath<GameObject>(Source);
        var variant = AssetDatabase.LoadAssetAtPath<GameObject>(Variant);
        var body = Skin(source, "-srBody");
        UnityReducedSkin.VerifyBindings(source, variant, body);
        foreach (var prefab in new[] { source, variant })
        {
            var actor = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            try
            {
                var face = Skin(actor, "-srFace");
                int index = face.sharedMesh.GetBlendShapeIndex(Arg("-srChannel"));
                var animator = actor.GetComponent<Animator>();
                animator.Rebind();
                for (int i = 0; i <= 4; i++)
                {
                    animator.Update(i == 0 ? 0 : .25f);
                    float weight = face.GetBlendShapeWeight(index);
                    if (!(Mathf.Abs(weight - (10 + 7.5f * i)) < .01f))
                        throw new InvalidOperationException($"Unexpected {prefab.name} face weight {weight} at step {i}");
                }
                var skin = Skin(actor, "-srBody");
                Debug.Log($"BODY_SAMPLE {prefab.name} vertices={skin.sharedMesh.vertexCount} slots={skin.sharedMaterials.Length} shapes={face.sharedMesh.blendShapeCount} samples=5");
            }
            finally { Object.DestroyImmediate(actor); }
        }
    }
}
