using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using SceneReplay.Unity;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object=UnityEngine.Object;

// Only copied to the disposable project by test_unity.py.
public static class BobPrefabSmoke
{
    static void Check(bool value,string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    static GameObject Edit(GameObject root,float width)
    {
        var request=JObject.Parse("{'mode':'bob','action':'preview','recipe':'bench','values':{}}");
        request["values"]["legWidth"]=width;
        var preview=UnityBob.Run(root,request);
        request["ticket"]=preview["ticket"];
        request["action"]="apply";
        return (GameObject)EditorUtility.InstanceIDToObject((int)UnityBob.Run(root,request)["instanceId"]);
    }

    static MeshFilter Leg(GameObject root)
    {
        var b=root.GetComponent<GeneratedModelBinding>();
        return b.parts[Array.IndexOf(b.partIds,"leftFront")];
    }

    static void Verify(float width)
    {
        var selected=GameObject.Find("selected");
        var other=GameObject.Find("other");
        var leg=Leg(selected);
        Check(Mathf.Abs(leg.sharedMesh.bounds.size.x-width)<1e-5f,"Selected geometry");
        Check(Mathf.Abs(Leg(other).sharedMesh.bounds.size.x-.06f)<1e-5f,"Sibling changed");
        var attachment=selected.GetComponent<GeneratedAttachment>();
        var sibling=other.GetComponent<GeneratedAttachment>();
        Check(attachment.part==leg && attachment.socket.parent==leg.transform && attachment.overrideValue==7,"Script reference or override");
        Check(sibling.part==Leg(other) && sibling.overrideValue==0,"Sibling component");
        Check(GameObject.Find("external").GetComponent<GeneratedAttachment>().socket==attachment.socket,"Lost cross-root link");
        Check(leg.name==Leg(other).name && leg.name=="duplicate","Lost display names");
        Check(leg.transform.parent.localScale.x==1.5f,"Lost intermediate transform");
        Check(GameObject.Find("external").GetComponent<FixedJoint>().connectedBody==leg.GetComponent<Rigidbody>(),"External reference");
        Check(PrefabUtility.GetCorrespondingObjectFromSource(leg)==PrefabUtility.GetCorrespondingObjectFromSource(Leg(other)),"Lost Prefab identity");
        Check(leg.GetComponent<MeshRenderer>().sharedMaterial.name=="manual","Lost material override");
        Check(selected.GetComponentInChildren<BoxCollider>().size==new Vector3(1,2,3),"Lost protected collider");
        Check(selected.GetComponent<GeneratedModelBinding>().parts.Length==5,"Broken serialized references");
        Check(PrefabUtility.IsPartOfPrefabInstance(selected),"Unpacked instance");
        UnityBob.Run(selected,new JObject {["action"]="inspect"});
    }

    public static void Save()
    {
        Check(File.Exists("bob-smoke.marker"),"Requires temporary test project");
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
        var model=Edit(null,.06f);
        BenchLayout.Compare(model);
        var group=new GameObject("frame").transform;
        group.SetParent(model.transform,false);
        group.localScale=new Vector3(1.5f,1,.7f);
        group.localRotation=Quaternion.Euler(0,17,0);
        int i=0;
        foreach (var f in model.GetComponent<GeneratedModelBinding>().parts)
        {
            f.transform.SetParent(group,false);
            AssetDatabase.CreateAsset(f.sharedMesh,"Assets/mesh"+i+".asset");
            AssetDatabase.CreateAsset(f.GetComponent<MeshRenderer>().sharedMaterial,"Assets/paint"+i+".mat");
            f.name="duplicate";
            i++;
        }
        Leg(model).gameObject.AddComponent<Rigidbody>().isKinematic=true;
        group.gameObject.AddComponent<BoxCollider>().size=new Vector3(1,2,3);
        var script=model.AddComponent<GeneratedAttachment>();
        script.part=Leg(model);
        script.socket=new GameObject("socket").transform;
        script.socket.SetParent(script.part.transform,false);
        var prefab=PrefabUtility.SaveAsPrefabAsset(model,"Assets/Base.prefab");
        Object.DestroyImmediate(model);
        var first=(GameObject)PrefabUtility.InstantiatePrefab(prefab);
        var variant=PrefabUtility.SaveAsPrefabAsset(first,"Assets/Variant.prefab");
        Object.DestroyImmediate(first);
        var outer=new GameObject("outer");
        var nested=(GameObject)PrefabUtility.InstantiatePrefab(variant);
        nested.transform.SetParent(outer.transform,false);
        var assembly=PrefabUtility.SaveAsPrefabAsset(outer,"Assets/Outer.prefab");
        Object.DestroyImmediate(outer);
        GameObject Instance(string name)
        {
            var obj=((GameObject)PrefabUtility.InstantiatePrefab(assembly)).transform.GetChild(0).gameObject;
            obj.name=name;
            PrefabUtility.RecordPrefabInstancePropertyModifications(obj);
            return obj;
        }
        var selected=Instance("selected");
        Instance("other");
        var leg=Leg(selected);
        var material=new Material(Shader.Find("Standard")){name="manual",color=Color.green};
        AssetDatabase.CreateAsset(material,"Assets/manual.mat");
        var renderer=leg.GetComponent<MeshRenderer>();
        renderer.sharedMaterial=material;
        PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
        new GameObject("external").AddComponent<FixedJoint>().connectedBody=leg.GetComponent<Rigidbody>();
        var attachment=selected.GetComponent<GeneratedAttachment>();
        attachment.overrideValue=7;
        PrefabUtility.RecordPrefabInstancePropertyModifications(attachment);
        GameObject.Find("external").AddComponent<GeneratedAttachment>().socket=attachment.socket;
        Verify(.06f);
        Edit(selected,.1f);
        Verify(.1f);
        Undo.PerformUndo();
        Verify(.06f);
        Undo.PerformRedo();
        Verify(.1f);
        Check(EditorSceneManager.SaveScene(selected.scene,"Assets/Fixture.unity"),"Scene save");
        AssetDatabase.SaveAssets();
        Debug.Log("Bob prefab saved");
    }

    public static void Restore()
    {
        Check(File.Exists("bob-smoke.marker"),"Requires temporary test project");
        AssetDatabase.ImportAsset("Assets/Base.prefab",ImportAssetOptions.ForceUpdate);
        EditorSceneManager.OpenScene("Assets/Fixture.unity");
        Verify(.1f);
        var selected=GameObject.Find("selected");
        var r=JObject.Parse("{'action':'discover','target':'structure'}");
        Check(((JArray)UnityBob.Run(selected,r)["matches"]).Count==2,"Must surface ambiguity");
        r=JObject.Parse("{'action':'preview','target':'front support width','change':{'unit':'cm','amount':-2}}");
        var preview=UnityBob.Run(selected,r);
        Check(preview["changed"].Count()==1 && (string)preview["changed"][0]=="leftFront","Semantic scope");
        r["ticket"]=preview["ticket"];
        r["action"]="apply";
        UnityBob.Run(selected,r);
        Verify(.08f);
        Undo.PerformUndo();
        Verify(.1f);
        // An inactive script may cache the old mesh directly instead of referring to its filter.
        // A new external dependency between preview and apply must also block the write.
        var probe=new GameObject("inactive consumer");
        probe.SetActive(false);
        var script=probe.AddComponent<GeneratedAttachment>();
        var mesh=Leg(selected).sharedMesh;
        var pending=JObject.Parse("{'action':'preview','values':{'legWidth':0.09}}");
        pending["ticket"]=UnityBob.Run(selected,pending)["ticket"];
        pending["action"]="apply";
        script.cachedMeshes=new[]{null,mesh};
        void Blocked(Action action,string dependency)
        {
            try { action(); }
            catch (InvalidOperationException ex) when (ex.Message.Contains(dependency))
            {
                Check(Leg(selected).sharedMesh==mesh,"Blocked update replaced mesh");
                Verify(.1f);
                return;
            }
            throw new Exception("Failed to guard "+dependency);
        }
        Blocked(()=>UnityBob.Run(selected,pending),"cachedMeshes");
        script.cachedMeshes=null;
        probe.AddComponent<MeshCollider>().sharedMesh=mesh;
        Blocked(()=>Edit(selected,.09f),"collider");
        Object.DestroyImmediate(probe);
        Leg(selected).gameObject.AddComponent<BoxCollider>();
        try { Edit(selected,.09f); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("protected collider"))
        {
            Check(Mathf.Abs(Leg(selected).sharedMesh.bounds.size.x-.1f)<1e-5f,"Rejected edit leaked");
            Debug.Log("Bob prefab restored");
            return;
        }
        throw new Exception("Failed to guard collider");
    }
}
