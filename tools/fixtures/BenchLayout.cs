using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using SceneReplay.Unity.Editor;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

// One-dimensional, known-size rigid benches. Measure execution, never human development time.
internal static class BenchLayout
{
    public static void Compare(GameObject template)
    {
        var root=new GameObject("Fixture");
        try
        {
            var row=Enumerable.Range(0,5).Select(i=>{
                var b=Object.Instantiate(template,root.transform);
                b.transform.localPosition=Vector3.forward*(-9+4*i);
                b.transform.localRotation=Quaternion.Euler(0,90,0);
                return b.transform;
            }).ToArray();
            var block=GameObject.CreatePrimitive(PrimitiveType.Cube);
            block.transform.SetParent(root.transform,false);
            block.transform.position=new Vector3(0,.4f,-3.4f);
            block.transform.localScale=new Vector3(.9f,.8f,2);
            var obstacle=block.GetComponent<Renderer>();
            const float gap=.6f, clearance=.2f;
            var initial=row.Select(t=>t.position).ToArray();
            var spec=new JObject { ["action"]="layout",["axis"]="z",["gap"]=gap,
                ["ids"]=new JArray(row.Select(UnitySessionId.Selector)),["skipObstacles"]=true,
                ["avoidIds"]=new JArray(UnitySessionId.Selector(block.transform)),["clearance"]=clearance };
            Action Checked()
            {
                var preview=UnitySceneFleet.Run(root,spec);
                return ()=>UnityEditPreview.Apply(root,(string)preview["ticket"]);
            }
            Action Native()
            {
                // Direct approach deliberately specializes in this straight row and single obstacle.
                var blocked=obstacle.bounds;
                var plan=row.Select(t=>t.position).ToArray();
                var bounds=row.Select(t=>t.GetComponentsInChildren<MeshRenderer>().Select(r=>r.bounds)
                    .Aggregate((a,b)=>{a.Encapsulate(b);return a;})).ToArray();
                float end=bounds[0].max.z;
                for(int i=1;i<plan.Length;i++)
                {
                    float start=end+gap;
                    if(start<blocked.max.z+clearance && start+bounds[i].size.z>blocked.min.z-clearance)
                        start=blocked.max.z+clearance;
                    plan[i].z+=start-bounds[i].min.z;
                    end=start+bounds[i].size.z;
                }
                return ()=>{
                    if (!obstacle.bounds.Equals(blocked) || !initial.SequenceEqual(row.Select(t=>t.position)))
                        throw new InvalidOperationException("Stale layout.");
                    Undo.IncrementCurrentGroup();
                    Undo.RegisterCompleteObjectUndo(row,"Bench spacing");
                    for (int i=1;i<row.Length;i++) row[i].position=plan[i];
                };
            }
            Vector3[] expected=null;
            foreach(var task in new Func<Action>[] {Native,Checked})
            {
                var samples=new double[7];
                for(int i=-1;i<samples.Length;i++)
                {
                    var timer=System.Diagnostics.Stopwatch.StartNew();
                    task()();
                    timer.Stop();
                    if(i>=0)samples[i]=timer.Elapsed.TotalMilliseconds;
                    var positions=row.Select(t=>t.position).ToArray();
                    expected??=positions;
                    if (positions.Where((p,j)=>(p-expected[j]).magnitude>.0001f).Any() ||
                        positions.Any(p=>Mathf.Abs(p.z+3.4f)<2.3999f) || block.transform.position.z!=-3.4f)
                        throw new InvalidOperationException("Layout mismatch or lost clearance.");
                    Undo.PerformUndo();
                    if (!initial.SequenceEqual(row.Select(t=>t.position))) throw new InvalidOperationException("Undo mismatch.");
                }
                var apply=task();
                var prior=block.transform.position;
                block.transform.position+=Vector3.forward;
                bool rejected=false;
                try { apply(); }
                catch(InvalidOperationException) { rejected=true; }
                finally { block.transform.position=prior; }
                if (!rejected || !initial.SequenceEqual(row.Select(t=>t.position))) throw new InvalidOperationException("Stale apply.");
                Array.Sort(samples);
                Debug.Log($"Bench {task.Method.Name} 7/7, stale rejected, median {samples[3]:F3} ms");
            }
        }
        finally { Object.DestroyImmediate(root); }
    }
}
