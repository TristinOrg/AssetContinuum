using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Stopwatch=System.Diagnostics.Stopwatch;

// Disposable copies only. All per-project paths, independent target indices and budgets are inputs.
// Execute once per Editor launch. Each arm starts from the original and then its own saved copy.
public static class FleetMaintenanceTrial
{
    static void Require(bool ok,string label)
    {
        if (!ok) throw new InvalidOperationException(label);
    }

    static string Snapshot(GameObject root,Transform[] movers)
    {
        var stamp=new Hash128();
        foreach (var t in root.GetComponentsInChildren<Transform>(true))
        {
            stamp.Append(t.name);
            stamp.Append(t.gameObject.activeSelf?1:0);
            var v=t.localPosition;
            if (movers.Contains(t)) v.x=0;
            stamp.Append(ref v);
            var rot=t.localRotation;
            stamp.Append(ref rot);
            var scale=t.localScale;
            stamp.Append(ref scale);
            stamp.Append(PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(t)??"");
            if (t.TryGetComponent<MeshRenderer>(out var r))
            {
                stamp.Append(r.enabled?1:0);
                foreach (var m in r.sharedMaterials)
                    stamp.Append(m ? GlobalObjectId.GetGlobalObjectIdSlow(m).ToString() : "-");
            }
        }
        return stamp.ToString();
    }

    static void RunArm(JToken spec,int index,int turn,bool native,bool reverse)
    {
        string arm=native?"direct":"checked";
        string key=(reverse?"FleetB-":"FleetA-")+index+"-"+arm;
        string output="Assets/"+key+"-"+turn+".unity";
        string input=turn==0 || (bool?)spec["expectMissingMesh"]==true ?(string)spec["scene"]:"Assets/"+key+"-"+(turn-1)+".unity";
        Require(input.StartsWith("Assets/",StringComparison.Ordinal) && input.EndsWith(".unity") &&
            !input.Contains("..") && !File.Exists(output),"Use an isolated scene copy and a fresh output.");
        var total=Stopwatch.StartNew();
        var scene=EditorSceneManager.OpenScene(input);
        // Optional fixture creation for projects without static rows. Use actual connected Prefab instances.
        if (turn==0 && spec["seed"]!=null)
        {
            var parent=new GameObject((string)spec["scope"]);
            var prefab=AssetDatabase.LoadAssetAtPath<GameObject>((string)spec["seed"]);
            foreach (var p in spec["positions"])
            {
                var go=(GameObject)PrefabUtility.InstantiatePrefab(prefab,parent.transform);
                go.transform.localPosition=p.ToObject<Vector3>();
                go.transform.localScale*=1+parent.transform.childCount*.03f;
                PrefabUtility.RecordPrefabInstancePropertyModifications(go.transform);
            }
        }
        var root=GameObject.Find((string)spec["scope"]);
        var row=spec["indices"].Values<int>().Select(i=>root.transform.GetChild(i)).ToArray();
        var gaps=spec["gaps"].Values<float>().ToArray();
        Require(gaps.Length>0 && turn<=gaps.Length && row.Length>=2,"Unexpected turn or row size");
        string expected=Snapshot(root,row);
        var initial=row.Select(t=>t.position).ToArray();
        void Verify(float? gap)
        {
            Require(expected==Snapshot(root,row),"Hierarchy, override or material drift");
            for (int i=0;i<row.Length;i++)
            {
                if (!gap.HasValue || i==0)
                    Require(Vector3.Distance(initial[i],row[i].position)<.0001f,"Anchor or undo changed");
                else
                {
                    float width=row[i].GetComponent<MeshRenderer>().bounds.min.x-
                        row[i-1].GetComponent<MeshRenderer>().bounds.max.x;
                    Require(Mathf.Abs(gap.Value-width)<.0001f,"Unexpected gap "+i+" "+width);
                }
            }
        }
        if (turn>0 && (bool?)spec["expectMissingMesh"]!=true)
        {
            Require(File.ReadAllText(key+".txt")==expected,"Reload drift");
            Require(Vector3.Distance(JObject.Parse(File.ReadAllText(key+".json")).ToObject<Vector3>(),initial[0])<.0001f,"Anchor drift");
            Verify(gaps[turn-1]);
        }
        if (turn==gaps.Length && (bool?)spec["expectMissingMesh"]!=true)
        {
            Debug.Log($"COST {key} {arm} reload {turn} 0 {total.Elapsed.TotalMilliseconds:F4}");
            return;
        }
        Material material=spec["material"]==null ? null : AssetDatabase.LoadAssetAtPath<Material>((string)spec["material"]);
        Require(spec["material"]==null || material,"Missing material");
        Bounds? region=spec["region"]?.ToObject<Bounds>();
        string name=(string)spec["name"];
        float gap=gaps[Math.Min(turn,gaps.Length-1)];
        Action Plan()=>native ? Direct(root,name,material,region,row.Length,gap) :
            Checked(root,name,material,region,row.Length,gap);
        if ((bool?)spec["expectMissingMesh"]==true)
        {
            Require(row.All(t=>!t.GetComponent<MeshFilter>().sharedMesh),"Reference now has geometry");
            bool blocked=false;
            try { Plan(); }
            catch (InvalidOperationException e) when (e.Message.Contains("missingMesh")) { blocked=true; }
            Require(blocked,"Expected missing geometry diagnostic");
            Verify(null);
            Debug.Log($"COST {key} {arm} missing {turn} 0 {total.Elapsed.TotalMilliseconds:F4}");
            return;
        }
        if (turn==1)
        {
            var stale=Plan();
            row[1].position+=Vector3.right*.09f;
            bool refused=false;
            try { stale(); }
            catch (InvalidOperationException) { refused=true; }
            Require(refused && (row[1].position-initial[1]-Vector3.right*.09f).magnitude<.0001f,"Lost newer edit");
            row[1].position=initial[1];
            Verify(null);
        }
        Plan()();
        Verify(gaps[turn]);
        Undo.PerformUndo();
        Verify(null);
        var timer=Stopwatch.StartNew();
        Plan()();
        timer.Stop();
        Verify(gaps[turn]);
        Require(EditorSceneManager.SaveScene(scene,output,true),"Cannot save output");
        File.WriteAllText(key+".txt",expected);
        File.WriteAllText(key+".json",JsonUtility.ToJson(initial[0]));
        Debug.Log($"COST {key} {arm} edit {turn} {timer.Elapsed.TotalMilliseconds:F4} {total.Elapsed.TotalMilliseconds:F4}");
    }

    public static void Run()
    {
        var tasks=JArray.Parse(File.ReadAllText("fleet-cases.json"));
        int turn=int.Parse(File.ReadAllText("fleet-turn.txt"));
        Require(turn>=0,"Invalid turn");
        int failures=0;
        foreach (bool flip in new[]{false,true})
        for (int i=0;i<tasks.Count;i++)
        foreach (bool native in new[]{turn%2==0 ^ flip,turn%2!=0 ^ flip})
        {
            try { RunArm(tasks[i],i,turn,native,flip); }
            catch (Exception ex) { Debug.LogError("FAIL "+i+" "+native+" "+ex); failures++; }
        }
        if (failures!=0 || tasks.Count==0) throw new Exception("Maintenance trial failed.");
    }

    // Specialized for single-renderer, static leaves on a horizontal row.
    static Action Direct(GameObject root,string name,Material material,Bounds? region,int count,float gap)
    {
        MeshRenderer[] Select()=>root.GetComponentsInChildren<MeshRenderer>()
            .Where(r=>r.enabled && r.transform.childCount==0 &&
                r.name.IndexOf(name,StringComparison.OrdinalIgnoreCase)>=0 &&
                (!material || r.sharedMaterials.Contains(material)) &&
                (!region.HasValue || region.Value.Contains(r.bounds.center)))
            .OrderBy(r=>r.bounds.center.x).ToArray();
        var row=Select();
        if (row.Length!=count || row.Any(r=>r.GetComponentInParent<Animator>() ||
            r.GetComponentInParent<Rigidbody>() || r.GetComponentInParent<Animation>()))
            throw new InvalidOperationException("Incomplete or driven row");
        if (row.Any(r=>!r.TryGetComponent<MeshFilter>(out var f) || !f.sharedMesh || f.sharedMesh.vertexCount==0))
            throw new InvalidOperationException("missingMesh");
        var boxes=row.Select(r=>r.bounds).ToArray();
        var targets=row.Select(r=>r.transform).ToArray();
        var moves=new Vector3[row.Length];
        float edge=boxes[0].max.x;
        for (int i=1;i<row.Length;i++)
        {
            float delta=edge+gap-boxes[i].min.x;
            moves[i]=targets[i].position+Vector3.right*delta;
            edge=boxes[i].max.x+delta;
        }
        return ()=>
        {
            if (!row.SequenceEqual(Select()) || row.Where((r,i)=>!r.bounds.Equals(boxes[i])).Any())
                throw new InvalidOperationException("Stale layout");
            Undo.IncrementCurrentGroup();
            Undo.RecordObjects(targets.Skip(1).ToArray(),"Space row");
            for (int i=1;i<targets.Length;i++)
            {
                targets[i].position=moves[i];
                if (PrefabUtility.IsPartOfPrefabInstance(targets[i]))
                    PrefabUtility.RecordPrefabInstancePropertyModifications(targets[i]);
            }
            Undo.FlushUndoRecordObjects();
        };
    }

    static Action Checked(GameObject root,string name,Material material,Bounds? region,int count,float gap)
    {
        var q=new JObject { ["action"]="inventory", ["name"]=name, ["kind"]="static",
            ["active"]=true, ["expectedCount"]=count };
        if (material) q["materialId"]=GlobalObjectId.GetGlobalObjectIdSlow(material).ToString();
        if (region is Bounds b)
        {
            JArray Point(Vector3 p)=>new(p.x,p.y,p.z);
            q["centerBox"]=new JArray(Point(b.min),Point(b.max));
        }
        var inventory=UnitySceneFleet.Run(root,q);
        q.Remove("action");
        q["revision"]=inventory["revision"];
        var plan=UnitySceneFleet.Run(root,new JObject { ["action"]="layout",["axis"]="x",["gap"]=gap,["query"]=q });
        return ()=>UnityEditPreview.Apply(root,(string)plan["ticket"]);
    }
}
