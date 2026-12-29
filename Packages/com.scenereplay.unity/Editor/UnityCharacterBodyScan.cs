using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using Face=SceneReplay.Unity.Editor.UnityCharacterContacts.Face;
using Node=SceneReplay.Unity.Editor.UnityCharacterContacts.Node;
using Search=SceneReplay.Unity.Editor.UnityCharacterContacts.Search;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Scan evaluated poses of one character with fixed topology and bindings.
    /// Reports touching surface pairs, including persistent clothing contacts. This is
    /// neither a solid containment test nor collision detection between sample times.</summary>
    public sealed class UnityCharacterBodyScan
    {
        // A later regression may follow hundreds of unchanged contacts. Keep enough
        // per-take triangle indices to locate it without growing the returned JSON.
        private const int MaxRegions=256,ExampleLimit=8,WitnessLimit=16384;
        private readonly string clip;
        private readonly float rate;
        private readonly int limit;
        private readonly BitArray[] contacts,crossings;
        private readonly List<Surface> surfaces=new();
        private readonly List<Region> regions=new();
        private readonly List<(Region a,Region b,bool near)> pairs=new();
        private readonly List<(int frame,int pair,int first,int second)> examples=new();
        private GameObject character;
        private int next,unverified,firstUnknown=-1,firstHit=-1,hitFrames,pairFrames,unassigned,selfPairs;
        private string reason;
        private int nearPairs,nearHits,remoteHits,crossingHits,adjacentPairs,adjacentHits;
        private long tests,seams,nearTouches;
        private bool bound;

        private sealed class Surface
        {
            internal SkinnedMeshRenderer skin;
            internal Mesh mesh;
            internal string path;
            internal Transform[] bones;
            internal int vertices,slots;
            internal Vector3[] positions,rest;
        }

        private sealed class Region
        {
            internal Surface surface;
            internal int slot;
            internal Transform bone,parent,grandparent,hand;
            internal string name,key;
            internal int[] indices,vertices;
            internal Face[] faces;
            internal Bounds box;
            internal Node tree;
            private int fitted=-1;

            internal void UpdateBounds()
            {
                var points=surface.positions;
                box=new Bounds(points[vertices[0]],Vector3.zero);
                for (int i=1;i<vertices.Length;i++) box.Encapsulate(points[vertices[i]]);
                box.Expand(.000002f);
            }

            // Only refit a region when another region actually overlaps its bounds.
            internal void Fit(int frame)
            {
                if (frame==fitted) return;
                var p=surface.positions;
                for (int i=0;i<faces.Length;i++)
                {
                    int t=faces[i].index,j=t*3;
                    faces[i]=new Face(t,p[indices[j]],p[indices[j+1]],p[indices[j+2]]);
                }
                if (tree==null) tree=new Node(faces,0,faces.Length);
                else tree.Refit(faces);
                fitted=frame;
            }

            internal JObject Describe()=>new() { ["path"]=surface.path,["slot"]=slot,["bone"]=name };
        }

        public UnityCharacterBodyScan(string clip,int frameCount,float frameRate,int maxTestsPerFrame=200000)
        {
            if (string.IsNullOrWhiteSpace(clip) || clip.Length>512 || frameCount is <1 or >65536 ||
                !float.IsFinite(frameRate) || frameRate<=0 || maxTestsPerFrame is <1 or >200000)
                throw new ArgumentException("Expected a clip, 1..65536 frames, positive fps and 1..200000 triangle tests per frame.");
            this.clip=clip;
            rate=frameRate;
            limit=maxTestsPerFrame;
            contacts=new BitArray[frameCount];
            crossings=new BitArray[frameCount];
        }

        private string Path(Transform t)
        {
            if (t==character.transform) return ".";
            string path=AnimationUtility.CalculateTransformPath(t,character.transform);
            if (path.Length>512 || path=="." || character.transform.Find(path)!=t)
                throw new InvalidOperationException("Ambiguous or external renderer or bone path.");
            return path;
        }

        private void Bind(SkinnedMeshRenderer[] skins)
        {
            if (skins.Length is 0 or >128) throw new InvalidOperationException("Expected 1..128 visible skinned renderers.");
            // Collapse helper bones and secondary-motion chains to their Humanoid region.
            // Generic rigs retain their actual weighted bone and parent.
            var roles=new HashSet<Transform>();
            var hands=new HashSet<Transform>();
            foreach (var animator in character.GetComponentsInChildren<Animator>())
                if (animator.avatar && animator.avatar.isValid && animator.isHuman)
                    for (int i=0;i<(int)HumanBodyBones.LastBone;i++)
                    {
                        var bone=animator.GetBoneTransform((HumanBodyBones)i);
                        if (bone) roles.Add(bone);
                        if (bone && (i==(int)HumanBodyBones.LeftHand || i==(int)HumanBodyBones.RightHand)) hands.Add(bone);
                    }
            Transform Joint(Transform t)
            {
                if (roles.Count!=0)
                    for (var p=t;p;p=p.parent) if (roles.Contains(p)) return p;
                return t;
            }
            int vertices=0,triangles=0;
            var paths=new HashSet<string>(StringComparer.Ordinal);
            foreach (var skin in skins)
            {
                var mesh=skin.sharedMesh;
                var path=Path(skin.transform);
                if (!paths.Add(path) || !mesh || !mesh.isReadable || mesh.subMeshCount>MaxRegions ||
                    (vertices+=mesh.vertexCount)>400000)
                    throw new InvalidOperationException("Missing, ambiguous, unreadable or oversized skin at "+path);
                var source=new Surface { skin=skin,mesh=mesh,path=path,bones=skin.bones,rest=mesh.vertices,
                    vertices=mesh.vertexCount,slots=mesh.subMeshCount };
                surfaces.Add(source);
                var owners=source.bones.Length==0 ? new Transform[mesh.vertexCount] :
                    UnityCharacterContacts.Owners(mesh,source.bones.Select(Joint).ToArray());
                for (int slot=0;slot<mesh.subMeshCount;slot++)
                {
                    if (mesh.GetTopology(slot)!=MeshTopology.Triangles ||
                        (triangles+=(int)(mesh.GetIndexCount(slot)/3))>400000)
                        throw new InvalidOperationException("Expected at most 400000 triangles across all skins.");
                    int[] indices=mesh.GetTriangles(slot);
                    var groups=new Dictionary<Transform,List<int>>();
                    var mixed=new List<int>();
                    for (int i=0;i<indices.Length;i+=3)
                    {
                        var a=owners[indices[i]];
                        var b=owners[indices[i+1]];
                        var c=owners[indices[i+2]];
                        Transform joint=a==b || a==c ? a : b==c ? b : null;
                        if (!joint) { mixed.Add(i/3); continue; }
                        if (!groups.TryGetValue(joint,out var faces)) groups.Add(joint,faces=new List<int>());
                        faces.Add(i/3);
                    }
                    // No majority at a joint seam. Test for actual crossings against
                    // other groups in this slot without treating a joint touch as a hit.
                    unassigned+=mixed.Count;
                    if (mixed.Count!=0) Add(null,mixed);
                    foreach (var entry in groups) Add(entry.Key,entry.Value);
                    void Add(Transform joint,List<int> ids)
                    {
                        if (regions.Count==MaxRegions) throw new InvalidOperationException("More than 256 body regions.");
                        string name=joint ? Path(joint) : null;
                        var faces=new Face[ids.Count];
                        var used=new HashSet<int>();
                        for (int i=0;i<ids.Count;i++)
                        {
                            int t=ids[i];
                            faces[i]=new Face(t,default,default,default);
                            for (int j=0;j<3;j++) used.Add(indices[3*t+j]);
                        }
                        var parent=joint ? Joint(joint.parent) : null;
                        regions.Add(new Region { surface=source,slot=slot,bone=joint,parent=parent,
                            grandparent=parent ? Joint(parent.parent) : null,
                            hand=joint ? hands.FirstOrDefault(h=>joint.IsChildOf(h)) : null,
                            name=name,key=path.Length+"#"+path+"#"+slot+"#"+name,indices=indices,
                            vertices=used.ToArray(),faces=faces });
                    }
                }
            }
            regions.Sort((a,b)=>StringComparer.Ordinal.Compare(a.key,b.key));
            for (int i=0;i<regions.Count;i++)
                for (int j=i+1;j<regions.Count;j++)
                {
                    var a=regions[i];
                    var b=regions[j];
                    bool near=false;
                    if (a.surface==b.surface && a.slot==b.slot)
                    {
                        // Parent and child regions share seams, but a folded limb can
                        // also cross itself well away from that seam. Ignore touch only.
                        bool adjacent=Adjacent(a,b);
                        if (adjacent) adjacentPairs++;
                        near=adjacent || !a.bone || !b.bone || a.parent==b.parent || a.grandparent==b.bone ||
                            b.grandparent==a.bone || a.hand && a.hand==b.hand;
                        if (near) nearPairs++;
                        selfPairs++;
                    }
                    pairs.Add((a,b,near));
                }
            if (pairs.Count==0) throw new InvalidOperationException("No distinct surfaces or weighted regions.");
            if ((long)pairs.Count*contacts.Length>64000000)
                throw new InvalidOperationException("Body scan exceeds 64 million region-pair frames.");
            bound=true;
        }

        private static bool Adjacent(Region a,Region b)=>a.surface==b.surface && a.slot==b.slot &&
            a.bone && b.bone && (a.parent==b.bone || b.parent==a.bone);

        /// <summary>Call after the pose and secondary motion have been evaluated. Frame indices start at zero.</summary>
        public void Sample(GameObject root,int frame)
        {
            if (!root || frame!=next || frame>=contacts.Length || frame>0 && root!=character)
                throw new ArgumentException("Sample the same character once per consecutive frame.");
            character=root;
            next++;
            if (frame>0 && !bound) { unverified++; return; }
            var search=new Search { body=true,maxTests=limit };
            int keep=examples.Count;
            try
            {
                var skins=root.GetComponentsInChildren<SkinnedMeshRenderer>().Where(s=>
                    s.gameObject.activeInHierarchy && s.enabled && !s.forceRenderingOff).ToArray();
                if (frame==0) Bind(skins);
                if (skins.Length!=surfaces.Count) throw new InvalidOperationException("Visible renderer count changed.");
                for (int i=0;i<skins.Length;i++)
                {
                    var s=surfaces[i];
                    if (skins[i]!=s.skin || !s.mesh || s.skin.sharedMesh!=s.mesh || s.mesh.vertexCount!=s.vertices ||
                        s.mesh.subMeshCount!=s.slots || !s.bones.SequenceEqual(s.skin.bones))
                        throw new InvalidOperationException("Skin or binding changed at "+s.path);
                    s.positions=UnityCharacterGeometry.Positions(s.skin,s.mesh);
                }
                foreach (var region in regions) region.UpdateBounds();
                var found=new BitArray(pairs.Count);
                var crossed=new BitArray(pairs.Count);
                int hits=0,local=0,remote=0,positive=0,adjacent=0;
                for (int i=0;i<pairs.Count;i++)
                {
                    var (a,b,near)=pairs[i];
                    if (!a.box.Intersects(b.box)) continue;
                    a.Fit(frame);
                    b.Fit(frame);
                    search.first=-1;
                    search.near=near;
                    search.crossing=false;
                    search.firstRest=a.surface.rest;
                    search.secondRest=b.surface.rest;
                    search.firstIndices=a.indices;
                    search.secondIndices=b.indices;
                    a.tree.FindPair(b.tree,a.faces,b.faces,search);
                    if (search.first<0) continue;
                    found[i]=true;
                    if (search.crossing) { crossed[i]=true; positive++; }
                    if (near) local++;
                    else if (a.surface==b.surface && a.slot==b.slot) remote++;
                    if (near && Adjacent(a,b)) adjacent++;
                    hits++;
                    if (examples.Count<WitnessLimit) examples.Add((frame,i,search.first,search.second));
                }
                contacts[frame]=found;
                crossings[frame]=crossed;
                nearHits+=local;
                adjacentHits+=adjacent;
                remoteHits+=remote;
                crossingHits+=positive;
                seams+=search.seamTouches;
                nearTouches+=search.nearTouches;
                pairFrames+=hits;
                if (hits!=0)
                {
                    hitFrames++;
                    if (firstHit<0) firstHit=frame;
                }
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or UnityException)
            {
                // Discard partial frames: neither a regression nor a fix can be inferred from them.
                examples.RemoveRange(keep,examples.Count-keep);
                if (firstUnknown<0) { firstUnknown=frame; reason=e.Message; }
                unverified++;
            }
            finally { tests+=Math.Min(limit,search.tests); }
        }

        private JObject Example(int frame,int pair,string kind)
        {
            var hit=new JObject {
                ["frame"]=frame,["kind"]=kind,["crossing"]=crossings[frame][pair],["nearJoint"]=pairs[pair].near,
                ["adjacentJoint"]=Adjacent(pairs[pair].a,pairs[pair].b),
                ["first"]=pairs[pair].a.Describe(),["second"]=pairs[pair].b.Describe()
            };
            if (kind!="contact") hit["triangleSource"]=kind=="removed" ? "baseline" : "candidate";
            int index=examples.FindIndex(e=>e.frame==frame && e.pair==pair);
            if (index>=0)
            {
                var match=examples[index];
                hit["triangles"]=new JArray(match.first,match.second);
            }
            else hit["triangleEvidenceUnavailable"]="witnessLimit";
            return hit;
        }

        public JObject Report()
        {
            var evidence=new JArray();
            foreach (var item in examples.Take(ExampleLimit))
                evidence.Add(Example(item.frame,item.pair,"contact"));
            return new JObject {
                ["clip"]=clip,["frameCount"]=contacts.Length,["frameRate"]=rate,
                ["complete"]=unverified==0 && next==contacts.Length,["renderers"]=surfaces.Count,
                ["regions"]=regions.Count,["eligiblePairs"]=pairs.Count,["selfPairs"]=selfPairs,
                ["nearSelfPairs"]=nearPairs,["remoteSelfPairs"]=selfPairs-nearPairs,
                ["adjacentSelfPairs"]=adjacentPairs,["adjacentCrossingPairFrames"]=adjacentHits,
                ["nearSelfPairFrames"]=nearHits,["remoteSelfPairFrames"]=remoteHits,
                ["crossingPairFrames"]=crossingHits,["ignoredSeamTouches"]=seams,["ignoredNearTouches"]=nearTouches,
                ["unassignedTriangles"]=unassigned,["triangleTests"]=tests,
                ["contactFrames"]=hitFrames,["contactPairFrames"]=pairFrames,["firstContactFrame"]=firstHit,
                ["omittedTriangleWitnesses"]=pairFrames-examples.Count,
                ["unverifiedFrames"]=unverified+contacts.Length-next,
                ["firstUnverifiedFrame"]=firstUnknown<0 && next<contacts.Length ? next : firstUnknown,
                ["reason"]=reason ?? (next<contacts.Length ? "Incomplete take." : null),["examples"]=evidence
            };
        }

        /// <summary>Compare matched renderer path, submesh and bone pairs at the same frame.
        /// Missing regions or incomplete samples cannot provide a passing report.</summary>
        public static JObject Compare(UnityCharacterBodyScan baseline,UnityCharacterBodyScan candidate,bool requireClear=false)
        {
            if (baseline==null || candidate==null || baseline.clip!=candidate.clip ||
                baseline.rate!=candidate.rate || baseline.contacts.Length!=candidate.contacts.Length)
                throw new ArgumentException("Compare body scans with the same clip, frame count and frame rate.");
            var before=baseline.Report();
            var after=candidate.Report();
            var map=new Dictionary<(string,string),int>();
            for (int i=0;i<baseline.pairs.Count;i++) map.Add((baseline.pairs[i].a.key,baseline.pairs[i].b.key),i);
            var matched=new List<(int a,int b)>();
            for (int i=0;i<candidate.pairs.Count;i++)
                if (map.TryGetValue((candidate.pairs[i].a.key,candidate.pairs[i].b.key),out int j)) matched.Add((j,i));
            int unmatched=baseline.pairs.Count+candidate.pairs.Count-2*matched.Count;
            bool complete=(bool)before["complete"] && (bool)after["complete"] && unmatched==0;
            int persistent=0,added=0,removed=0,escalated=0;
            var issues=new JArray();
            for (int frame=0;frame<candidate.contacts.Length;frame++)
            {
                var a=baseline.contacts[frame];
                var b=candidate.contacts[frame];
                if (a==null || b==null) continue;
                foreach (var pair in matched)
                {
                    bool old=a[pair.a],current=b[pair.b];
                    if (old && current)
                    {
                        persistent++;
                        if (!baseline.crossings[frame][pair.a] && candidate.crossings[frame][pair.b])
                        {
                            if (++escalated<=ExampleLimit) issues.Add(candidate.Example(frame,pair.b,"touchToCrossing"));
                        }
                        else if (persistent-escalated<=ExampleLimit) issues.Add(candidate.Example(frame,pair.b,"persistent"));
                    }
                    else if (current)
                    {
                        if (++added<=ExampleLimit) issues.Add(candidate.Example(frame,pair.b,"new"));
                    }
                    else if (old && ++removed<=ExampleLimit) issues.Add(baseline.Example(frame,pair.a,"removed"));
                }
            }
            return new JObject {
                ["clip"]=candidate.clip,["frameCount"]=candidate.contacts.Length,["frameRate"]=candidate.rate,
                ["complete"]=complete,["passed"]=complete && added==0 && escalated==0 && (!requireClear || persistent==0),
                ["requireClear"]=requireClear,["baseline"]=before,["candidate"]=after,["unmatchedPairs"]=unmatched,
                ["persistentPairFrames"]=persistent,["newPairFrames"]=added,["removedPairFrames"]=removed,
                ["touchToCrossingPairFrames"]=escalated,
                ["issues"]=issues,["issuesOmitted"]=persistent+added+removed-issues.Count
            };
        }
    }
}
