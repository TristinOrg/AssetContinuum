using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Page a large hierarchy, then address an explicit, disjoint subset for group edits.</summary>
    public static class UnitySceneFleet
    {
        private static string Id(Transform target)=>UnitySessionId.Selector(target);

        private static int Integer(JObject obj,string name,int fallback,int min,int max)
        {
            var v=obj[name];
            if (v==null) return fallback;
            if (v.Type!=JTokenType.Integer || (double)v<min || (double)v>max)
                throw new ArgumentException("shape.scene.range: invalid "+name);
            return (int)v;
        }

        public static JObject Run(GameObject root,JObject request)
        {
            UnityModelEdit.RequireScene(root);
            return (string)request["action"] switch
            {
                "inventory"=>Inventory(root,request),
                "layout"=>Layout(root,request),
                "bookmark"=>Bookmark(root,request),
                "resolve"=>ResolveBookmark(root,request),
                _=>throw new ArgumentException("shape.scene.action: use inventory, layout, bookmark or resolve.")
            };
        }

        // Compose local transforms without cancelling two large world-space positions.
        // Root translation and rotation move the assembly rigidly. Its scale still affects the part.
        private static Matrix4x4 Frame(Transform root, Transform part)
        {
            var matrix = Matrix4x4.identity;
            for (var t = part; t != root; t = t.parent)
                matrix = Matrix4x4.TRS(t.localPosition, t.localRotation, t.localScale) * matrix;
            return Matrix4x4.Scale(root.localScale) * matrix;
        }

        private static JArray Basis(Matrix4x4 frame) => new JArray(
            UnityMeshRegions.Vec(frame.GetColumn(0)), UnityMeshRegions.Vec(frame.GetColumn(1)),
            UnityMeshRegions.Vec(frame.GetColumn(2)));

        private static bool SameBasis(Matrix4x4 frame, JArray basis)
        {
            for (int i = 0; i < 3; i++)
            {
                var expected = UnityMeshEdit.Vector(basis[i]);
                Vector3 actual = frame.GetColumn(i);
                if (!((actual - expected).magnitude <= expected.magnitude * 1e-6f)) return false;
            }
            return true;
        }

        // The bookmark is caller-held evidence, never a write ticket. Names only help with manual review.
        private static JObject Bookmark(GameObject root,JObject request)
        {
            UnityMeshEdit.Fields(request,"action","nodeId");
            if (request["nodeId"]?.Type!=JTokenType.String || string.IsNullOrWhiteSpace((string)request["nodeId"]))
                throw new ArgumentException("shape.scene.bookmark: supply a current inventory ID.");
            if (string.IsNullOrEmpty(root.scene.path) || root.scene.isDirty)
                throw new InvalidOperationException("shape.scene.save: save the scene before bookmarking a part.");
            var part=UnityModelEdit.Resolve(root,root.GetComponent<UnityShapeModel>(),(string)request["nodeId"]);
            var mesh=part.GetComponent<MeshFilter>()?.sharedMesh;
            if (mesh==null) throw new ArgumentException("shape.scene.bookmark: choose a static mesh.");
            var frame=Frame(root.transform,part);
            var locator=new JObject {
                ["version"]=2,["root"]=GlobalObjectId.GetGlobalObjectIdSlow(root.transform).ToString(),
                ["part"]=GlobalObjectId.GetGlobalObjectIdSlow(part).ToString(),["name"]=part.name,
                ["geometry"]=UnitySelectionStamp.MeshContent(mesh),
                ["collision"]=UnitySelectionStamp.CollisionContent(part),
                ["basis"]=Basis(frame),
                ["position"]=UnityMeshRegions.Vec(frame.GetColumn(3))
            };
            return new JObject { ["bookmark"]=locator };
        }

        internal static JObject ResolveBookmark(GameObject root,JObject request,bool includeCandidates=true)
        {
            UnityMeshEdit.Fields(request,"action","bookmark");
            var bookmark=request["bookmark"] as JObject;
            UnityMeshEdit.Fields(bookmark,"version","root","part","name","geometry","position","basis","collision");
            if (bookmark["version"]?.Type!=JTokenType.Integer || (double)bookmark["version"] is not (1 or 2) ||
                ((int)bookmark["version"]==2 && (bookmark["basis"] is not JArray { Count: 3 } ||
                    bookmark["collision"]?.Type!=JTokenType.String)) ||
                new[]{"root","part","name","geometry"}.Any(k=>bookmark[k]?.Type!=JTokenType.String) ||
                !GlobalObjectId.TryParse((string)bookmark["root"],out var origin) ||
                !GlobalObjectId.TryParse((string)bookmark["part"],out var id) ||
                origin.identifierType!=2 || id.identifierType!=2 || !id.assetGUID.Equals(origin.assetGUID))
                throw new ArgumentException("shape.scene.bookmark: expected a valid scene bookmark.");
            var position=UnityMeshEdit.Vector(bookmark["position"]);

            JObject Refuse(string reason)
            {
                // Script approval only consumes the refusal reason. Inventory can hash an
                // entire unrelated hierarchy and is reserved for interactive recovery.
                if (!includeCandidates) return new JObject { ["resolved"]=false,["reason"]=reason };
                string name=(string)bookmark["name"];
                var hints=Inventory(root,new JObject { ["name"]=name.Substring(0,Math.Min(128,name.Length)),
                    ["kind"]="static",["limit"]=8 });
                return new JObject { ["resolved"]=false,["reason"]=reason,
                    ["candidates"]=hints["rows"],["matched"]=hints["matched"] };
            }

            if (!origin.Equals(GlobalObjectId.GetGlobalObjectIdSlow(root.transform))) return Refuse("root");
            // V1 recorded neither the basis nor the collision volume. Never infer those retroactively.
            if ((int)bookmark["version"]==1) return Refuse("legacy");
            var target=GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) as Transform;
            if (target==null || !target.IsChildOf(root.transform) ||
                !id.Equals(GlobalObjectId.GetGlobalObjectIdSlow(target))) return Refuse("missing");
            var mesh=target.GetComponent<MeshFilter>()?.sharedMesh;
            if (mesh==null || UnitySelectionStamp.MeshContent(mesh)!=(string)bookmark["geometry"]) return Refuse("geometry");
            var frame=Frame(root.transform,target);
            if ((Vector3)frame.GetColumn(3)!=position || !SameBasis(frame,(JArray)bookmark["basis"]))
                return Refuse("pose");
            if (UnitySelectionStamp.CollisionContent(target)!=(string)bookmark["collision"])
                return Refuse("collision");
            string node=root.TryGetComponent<UnityShapeModel>(out var model) && model.TryGetNodeId(target,out var binding)
                ? binding : Id(target);
            return new JObject { ["resolved"]=true,["nodeId"]=node,["name"]=target.name,
                ["renamed"]=target.name!=(string)bookmark["name"],["position"]=UnityMeshRegions.Vec(target.position) };
        }

        // Inventory compares individual visible static surfaces. Layout measures subtrees.
        internal static bool Surface(Transform node,out Bounds box)
        {
            box=default;
            if (!node.gameObject.activeInHierarchy || !node.TryGetComponent<MeshRenderer>(out var renderer) ||
                !renderer.enabled || renderer.forceRenderingOff || node.GetComponentInParent<SkinnedMeshRenderer>() ||
                !node.TryGetComponent<MeshFilter>(out var filter) || !filter.sharedMesh || filter.sharedMesh.vertexCount==0)
                return false;
            box=renderer.bounds;
            if (!float.IsFinite(box.center.sqrMagnitude+box.size.sqrMagnitude))
                throw new ArgumentException("shape.scene.spatial: invalid world bounds.");
            return true;
        }

        private static bool OnSide(Bounds a,Bounds b,string side)=>side switch
        {
            "left"=>a.max.x<=b.min.x, "right"=>a.min.x>=b.max.x,
            "below"=>a.max.y<=b.min.y, "above"=>a.min.y>=b.max.y,
            "behind"=>a.max.z<=b.min.z, "front"=>a.min.z>=b.max.z,
            _=>true
        };

        internal static IEnumerable<Transform> Traverse(GameObject root)
        {
            var stack=new Stack<Transform>();
            stack.Push(root.transform);
            int visited=0;
            while (stack.Count>0)
            {
                var node=stack.Pop();
                if (++visited+node.childCount+stack.Count>50000)
                    throw new ArgumentException("shape.scene.limit: select up to 50000 transforms.");
                for (int i=node.childCount-1;i>=0;i--) stack.Push(node.GetChild(i));
                yield return node;
            }
        }

        private static Transform Driver(Transform node)
        {
            for (var t=node;t;t=t.parent)
                if (Driven(t)) return t;
            return null;
        }

        private static bool Driven(Transform t) =>
            t.GetComponent<Rigidbody>() || t.GetComponent<ArticulationBody>() ||
            t.GetComponent<Animator>() || t.GetComponent<Animation>();

        private static void RequireUncontrolled(IEnumerable<Transform> targets)
        {
            foreach (var part in targets)
            {
                var driver=Driver(part) ?? Traverse(part.gameObject).FirstOrDefault(Driven);
                if (driver)
                    throw new ArgumentException("shape.scene.driven: "+Id(part)+
                        " belongs to a physics or animation hierarchy at "+Id(driver)+".");
            }
        }

        // Opt-in assembly scope always means one complete direct child, including its LOD levels.
        private sealed class AssemblyInfo
        {
            internal Bounds box;
            internal int members;
            internal long faces;
            internal Hash128 stamp;
            internal readonly List<Transform> surfaces=new();

            internal static AssemblyInfo Read(Transform parent,out string reason)
            {
                reason="driver";
                if (Driver(parent.parent)) return null;
                var info=new AssemblyInfo();
                foreach (var child in Traverse(parent.gameObject))
                {
                    if (++info.members>4096) throw new ArgumentException("shape.scene.assembly: narrow the assembly.");
                    if (!child.gameObject.activeInHierarchy) { reason="inactive"; return null; }
                    if (Driven(child)) { reason="driver"; return null; }
                    UnitySessionId.Append(ref info.stamp,child);
                    UnitySessionId.Append(ref info.stamp,child.parent);
                    info.stamp.Append(child.name);
                    var matrix=child.localToWorldMatrix;
                    info.stamp.Append(ref matrix);
                    if (!child.GetComponent<Renderer>()) continue;
                    if (!Surface(child,out var bounds)) { reason="unsupportedRenderer"; return null; }
                    if (info.surfaces.Count==0) info.box=bounds;
                    else info.box.Encapsulate(bounds);
                    info.surfaces.Add(child);
                    var mesh=child.GetComponent<MeshFilter>().sharedMesh;
                    UnitySessionId.Append(ref info.stamp,mesh);
                    info.stamp.Append(ref bounds);
                    for (int s=0;s<mesh.subMeshCount;s++)
                        if (mesh.GetTopology(s)==MeshTopology.Triangles) info.faces+=mesh.GetIndexCount(s)/3;
                }
                reason="noSurface";
                return info.surfaces.Count>0 ? info : null;
            }
        }

        /// <summary>Annotate a static inventory page for the current shot without filtering its edit targets.</summary>
        public static JObject InspectFrame(GameObject root,JObject request,Camera camera)
        {
            UnityModelEdit.RequireScene(root);
            RequireCamera(root,camera);
            if (request==null || (string)request["action"]!="inventory" || (string)request["kind"]!="static")
                throw new ArgumentException("shape.scene.frame: use a static inventory request.");
            return Inventory(root,request,camera);
        }

        private static JObject Inventory(GameObject root,JObject request,Camera camera=null)
        {
            // Framing is evidence for this shot only. Never narrow a layout query or stamp
            // a selection with camera state. A bounds intersection does not prove visibility.
            var planes=camera ? GeometryUtility.CalculateFrustumPlanes(camera) : null;
            UnityMeshEdit.Fields(request,"action","name","exactName","underId","role","kind","offset","limit","revision","active","evidence","visibleFrom","spatial","materialId","expectedCount","centerBox");
            int offset=Integer(request,"offset",0,0,50000), limit=Integer(request,"limit",50,1,200);
            foreach (var field in new[]{"name","exactName","underId","role","kind","revision","evidence"})
                if (request[field]!=null && (request[field].Type!=JTokenType.String || ((string)request[field]).Length>128))
                    throw new ArgumentException("shape.scene.filter: invalid "+field);
            string name=(string)request["name"],role=(string)request["role"],kind=(string)request["kind"];
            if (kind is not (null or "static" or "skin" or "group" or "assembly"))
                throw new ArgumentException("shape.scene.filter: invalid kind.");
            int expected=Integer(request,"expectedCount",-1,0,50000);
            Material material=null;
            if (request["materialId"] is JToken selector)
            {
                if (kind!="static" || selector.Type!=JTokenType.String || ((string)selector).Length>128 ||
                    !GlobalObjectId.TryParse((string)selector,out var key) ||
                    !(material=GlobalObjectId.GlobalObjectIdentifierToObjectSlow(key) as Material) ||
                    !EditorUtility.IsPersistent(material) || (string)selector!=GlobalObjectId.GetGlobalObjectIdSlow(material).ToString())
                    throw new ArgumentException("shape.scene.material: use a persistent materialId with kind static.");
            }
            string exact=(string)request["exactName"],under=(string)request["underId"];
            if (exact!=null && (name!=null || exact.Length==0))
                throw new ArgumentException("shape.scene.filter: use either name or a nonempty exactName.");
            var scope=under==null?root.transform:UnitySessionId.Resolve(under);
            if (!scope || !scope.IsChildOf(root.transform) || under!=null && Id(scope)!=under)
                throw new ArgumentException("shape.scene.scope: underId must name an in-scope transform.");
            var assemblies=kind=="assembly"?new Dictionary<Transform,AssemblyInfo>():null;
            var rows=new JArray();
            var revision=new Hash128();
            revision.Append(under??"");
            revision.Append(exact??"");
            if (material) revision.Append((string)request["materialId"]);
            Vector3 low=default,high=default;
            bool bounded=request["centerBox"]!=null;
            if (bounded)
            {
                if (kind is not ("static" or "assembly") || request["centerBox"] is not JArray { Count:2 } boxLimits ||
                    boxLimits.Any(v=>v is not JArray { Count:3 }))
                    throw new ArgumentException("shape.scene.centerBox: use static or assembly and two world-space corners.");
                low=UnityMeshEdit.Vector(boxLimits[0]);
                high=UnityMeshEdit.Vector(boxLimits[1]);
                for (int d=0;d<3;d++)
                    if (!(low[d]<=high[d]) || !float.IsFinite(high[d]-low[d]))
                        throw new ArgumentException("shape.scene.centerBox: expected ordered finite corners.");
                revision.Append(ref low);
                revision.Append(ref high);
            }
            UnitySessionId.Append(ref revision,root.transform);
            revision.Append(name??"");
            revision.Append(role??"");
            revision.Append(kind??"");
            if (request["active"]!=null && request["active"].Type!=JTokenType.Boolean)
                throw new ArgumentException("shape.scene.filter: active must be boolean.");
            bool? active=(bool?)request["active"];
            string evidence=(string)request["evidence"];
            revision.Append(active?.ToString()??"any");
            revision.Append(evidence??"");
            Transform anchor=null;
            Bounds origin=default;
            string direction=null;
            bool farthest=false;
            float radius=float.PositiveInfinity;
            List<(Transform node,UnityPartRecognition.Match match,long faces,float distance)> hits=null;
            if (request["spatial"] is JToken token)
            {
                var spatial=token as JObject;
                UnityMeshEdit.Fields(spatial,"referenceId","direction","maxDistance","order");
                if (spatial["referenceId"]?.Type!=JTokenType.String || ((string)spatial["referenceId"]).Length>128 ||
                    (spatial["direction"]!=null && spatial["direction"].Type!=JTokenType.String) ||
                    (spatial["order"]!=null && spatial["order"].Type!=JTokenType.String) ||
                    (direction=(string)spatial["direction"]) is not (null or "left" or "right" or "above" or "below" or "front" or "behind") ||
                    (string)spatial["order"] is not (null or "nearest" or "farthest") ||
                    kind is not (null or "static" or "assembly") || active==false || (offset>0 && request["revision"]==null))
                    throw new ArgumentException("shape.scene.spatial: use active static meshes, a referenceId and a revision for later pages.");
                anchor=UnitySessionId.Resolve((string)spatial["referenceId"]);
                if (!anchor || Id(anchor)!=(string)spatial["referenceId"] || !anchor.IsChildOf(root.transform))
                    throw new ArgumentException("shape.scene.spatial: invalid reference.");
                if (assemblies!=null)
                {
                    var reference=AssemblyInfo.Read(anchor,out _);
                    if (reference==null)
                        throw new ArgumentException("shape.scene.spatial: select a complete static reference assembly.");
                    origin=reference.box;
                    revision.Append(ref reference.stamp);
                }
                else if (!Surface(anchor,out origin))
                    throw new ArgumentException("shape.scene.spatial: select an in-scope visible static mesh as reference.");
                if (spatial["maxDistance"]!=null) radius=UnityMeshEdit.Number(spatial["maxDistance"],0,100000);
                farthest=(string)spatial["order"]=="farthest";
                revision.Append("worldAabb");
                UnitySessionId.Append(ref revision,anchor);
                revision.Append(ref origin);
                revision.Append(direction??"");
                revision.Append(ref radius);
                revision.Append(farthest?1:0);
                hits=new();
            }
            UnitySceneSight sight=null;
            if (request["visibleFrom"] is JToken observer)
            {
                if (kind is not (null or "static" or "assembly") || active==false || (offset>0 && request["revision"]==null))
                    throw new ArgumentException("shape.scene.sight: use active static meshes and a revision for later pages.");
                sight=new UnitySceneSight(root,UnityMeshEdit.Vector(observer),ref revision);
            }
            JObject Row(Transform node,string type,UnityPartRecognition.Match match,long faces)
            {
                var row=new JObject { ["id"]=Id(node),["parent"]=node==root.transform?null:Id(node.parent),
                    ["name"]=node.name,["kind"]=type,["role"]=match.Role,["evidence"]=match.Evidence,
                    ["active"]=node.gameObject.activeInHierarchy,["triangles"]=faces,
                    ["position"]=UnityMeshRegions.Vec(node.position) };
                if (type=="static")
                {
                    row["leaf"]=node.childCount==0;
                    if (node.TryGetComponent<MeshRenderer>(out var renderer))
                        row["materialIds"]=new JArray(renderer.sharedMaterials.Select(m=>
                            m && EditorUtility.IsPersistent(m) ? GlobalObjectId.GetGlobalObjectIdSlow(m).ToString() : null));
                    if (Driver(node) is Transform driver) row["drivenBy"]=Id(driver);
                    if (Surface(node,out var bounds))
                    {
                        row["boundsMin"]=UnityMeshRegions.Vec(bounds.min);
                        row["boundsMax"]=UnityMeshRegions.Vec(bounds.max);
                        if (planes!=null)
                            row["framing"]=(camera.cullingMask & (1<<node.gameObject.layer))==0 ? "layerExcluded" :
                                GeometryUtility.TestPlanesAABB(planes,bounds) ? "intersectsFrustum" : "outsideFrustum";
                    }
                    else if (planes!=null) row["framing"]="unavailable";
                }
                if (assemblies!=null)
                {
                    var info=assemblies[node];
                    row["members"]=info.members;
                    row["surfaces"]=info.surfaces.Count;
                    row["boundsMin"]=UnityMeshRegions.Vec(info.box.min);
                    row["boundsMax"]=UnityMeshRegions.Vec(info.box.max);
                }
                sight?.Describe(node,row);
                return row;
            }
            var skipped=new JArray();
            int matched=0,visited=0,skippedCount=0;
            void Skip(Transform node,string reason)
            {
                skippedCount++;
                UnitySessionId.Append(ref revision,node);
                revision.Append(node.name);
                revision.Append(reason);
                if (skipped.Count<8) skipped.Add(new JObject {
                    ["id"]=Id(node), ["name"]=node.name, ["reason"]=reason });
            }
            long triangles=0;
            var totals=new Dictionary<string,int>();
            var meta=root.GetComponent<UnityShapeModel>()?.EnumerateSemantics().ToDictionary(x=>x.Key,x=>x.Value);
            foreach (var node in Traverse(scope.gameObject))
            {
                visited++;
                if (under!=null && node==scope) continue;
                if (assemblies!=null && node.parent!=scope) continue;
                // Exclude the whole hierarchy that contains or contributes to the anchor bounds.
                if (assemblies!=null && anchor && (anchor.IsChildOf(node) || node.IsChildOf(anchor))) continue;
                if (exact!=null && !string.Equals(node.name,exact,StringComparison.Ordinal)) continue;
                if (active.HasValue && node.gameObject.activeInHierarchy!=active.Value) continue;
                if (name!=null && node.name.IndexOf(name,StringComparison.OrdinalIgnoreCase)<0) continue;
                var skin=node.GetComponent<SkinnedMeshRenderer>();
                var filter=node.GetComponent<MeshFilter>();
                var mesh=skin!=null?skin.sharedMesh:filter!=null?filter.sharedMesh:null;
                string type=assemblies!=null?"assembly":skin!=null?"skin":mesh!=null?"static":"group";
                // TextMesh supplies its own geometry. An explicit filter still needs a real mesh.
                bool missing=kind=="static" && !skin && (!mesh || mesh.vertexCount==0) &&
                    node.TryGetComponent<MeshRenderer>(out _) && (filter || !node.TryGetComponent<TextMesh>(out _));
                if (kind!=null && type!=kind && !missing) continue;
                if (material && (!node.TryGetComponent<MeshRenderer>(out var renderer) ||
                    !renderer.sharedMaterials.Contains(material))) continue;
                UnityPartSemantics semantics=null;
                meta?.TryGetValue(node,out semantics);
                var match=UnityPartRecognition.Identify(node,semantics);
                if (role!=null && role!=match.Role) continue;
                if (evidence!=null && evidence!=match.Evidence) continue;
                // A renderer with no geometry cannot be classified by bounds. Never treat its
                // zero-sized placeholder as a point or silently lay out the remaining subset.
                if (missing)
                {
                    Skip(node,"missingMesh");
                    continue;
                }
                float distance=0;
                Bounds box=default;
                bool visible=type=="static" && Surface(node,out box);
                AssemblyInfo group=null;
                if (assemblies!=null)
                {
                    group=AssemblyInfo.Read(node,out var reason);
                    if (group==null)
                    {
                        // Non-mesh helpers (lights, particles, sockets) are not assembly candidates.
                        if (node.GetComponentInChildren<MeshRenderer>(true) ||
                            node.GetComponentInChildren<SkinnedMeshRenderer>(true))
                            Skip(node,reason);
                        continue;
                    }
                    box=group.box;
                    visible=true;
                }
                if (bounded && (!visible || box.center.x<low.x || box.center.x>high.x ||
                    box.center.y<low.y || box.center.y>high.y || box.center.z<low.z || box.center.z>high.z)) continue;
                if (hits!=null)
                {
                    if (!visible || node==anchor || !OnSide(box,origin,direction)) continue;
                    distance=Vector3.Max(Vector3.zero,UnitySpatialRelations.SignedGap(box,origin)).magnitude;
                    if (!float.IsFinite(distance)) throw new ArgumentException("shape.scene.spatial: invalid distance.");
                    if (distance>radius) continue;
                }
                if (type=="static")
                {
                    UnitySessionId.Append(ref revision,Driver(node));
                    UnitySessionId.Append(ref revision,mesh);
                    revision.Append(node.childCount);
                    revision.Append(visible?1:0);
                    if (visible) revision.Append(ref box);
                }
                if (sight!=null && (!visible || !sight.Visible(node,group?.surfaces))) continue;
                long faces=0;
                if (group!=null)
                {
                    revision.Append(ref group.stamp);
                    assemblies.Add(node,group);
                    faces=group.faces;
                }
                else if (mesh!=null)
                    for (int s=0;s<mesh.subMeshCount;s++)
                        if (mesh.GetTopology(s)==MeshTopology.Triangles) faces+=mesh.GetIndexCount(s)/3;
                var matrix=node.localToWorldMatrix;
                UnitySessionId.Append(ref revision, node);
                UnitySessionId.Append(ref revision, node.parent);
                revision.Append(node.name);
                revision.Append(match.Role);
                revision.Append(match.Evidence);
                revision.Append(type);
                revision.Append(ref faces);
                revision.Append(ref matrix);
                revision.Append(node.gameObject.activeInHierarchy?1:0);
                triangles+=faces;
                totals.TryGetValue(type,out int number);
                totals[type]=number+1;
                matched++;
                if (hits!=null) hits.Add((node,match,faces,distance));
                else if (matched>offset && rows.Count<limit) rows.Add(Row(node,type,match,faces));
            }
            if (expected>=0 && matched!=expected)
                throw new InvalidOperationException($"shape.scene.count: expected {expected} matches, found {matched}, skipped {skippedCount} ({(string)skipped.First?["reason"]??"none"}). Inspect the selection.");
            if (request["revision"]!=null && (string)request["revision"]!=revision.ToString())
                throw new InvalidOperationException("shape.scene.changed: restart paging with the current hierarchy.");
            if (hits!=null)
            {
                // Stable ordering preserves hierarchy traversal for ties. Materialize JSON only on the requested page.
                foreach (var hit in hits.OrderBy(h=>farthest ? -h.distance : h.distance).Skip(offset).Take(limit))
                {
                    var row=Row(hit.node,assemblies==null?"static":"assembly",hit.match,hit.faces);
                    row["distance"]=hit.distance;
                    rows.Add(row);
                }
            }
            var page=new JObject { ["matched"]=matched,["visited"]=visited,["counts"]=JObject.FromObject(totals),
                ["triangles"]=triangles,["revision"]=revision.ToString(),["rows"]=rows,
                ["next"]=offset+rows.Count<matched?new JValue(offset+rows.Count):JValue.CreateNull() };
            if (assemblies!=null || skippedCount!=0)
            {
                page["skippedCount"]=skippedCount;
                page["skipped"]=skipped;
            }
            return page;
        }

        // Clothing renderers can live on siblings of the bones they reference.
        internal static List<GameObject> LoadedTrees(GameObject root)
        {
            // Bindings are live object references. An additive scene may drive this selection
            // even when the references cannot be serialized across scene files.
            var trees=new List<GameObject>(root.scene.GetRootGameObjects());
            for (int i=0;i<UnityEngine.SceneManagement.SceneManager.sceneCount;i++)
            {
                var scene=UnityEngine.SceneManagement.SceneManager.GetSceneAt(i);
                if (scene!=root.scene && scene.isLoaded) trees.AddRange(scene.GetRootGameObjects());
            }
            return trees;
        }

        internal static void RequireConstraintIsolation(GameObject root,HashSet<Transform> writes)
        {
            if (writes.Count>0) RequireConstraintIsolation(LoadedTrees(root),writes);
        }

        private static void RequireConstraintIsolation(IEnumerable<GameObject> trees,HashSet<Transform> writes)
        {
            // A live constraint can overwrite the destination or carry an object
            // outside the reviewed hierarchy along with a moving source.
            bool Moves(Transform t)
            {
                for (;t;t=t.parent) if (writes.Contains(t)) return true;
                return false;
            }
            foreach (var tree in trees)
            foreach (var constraint in tree.GetComponentsInChildren<IConstraint>(true))
            {
                if (constraint is not Behaviour driver || !driver.isActiveAndEnabled ||
                    !constraint.constraintActive || constraint.weight==0) continue;
                void Reject(Transform source)
                {
                    throw new ArgumentException($"shape.scene.constraint: {driver.GetType().Name} on {Id(driver.transform)} depends on moving or driven transform {Id(source)}.");
                }
                if (Moves(driver.transform)) Reject(driver.transform);
                for (int i=0;i<constraint.sourceCount;i++)
                {
                    var binding=constraint.GetSource(i);
                    if (binding.weight!=0 && Moves(binding.sourceTransform)) Reject(binding.sourceTransform);
                }
                if (constraint is LookAtConstraint look && look.useUpObject && Moves(look.worldUpObject))
                    Reject(look.worldUpObject);
                if (constraint is AimConstraint aim &&
                    aim.worldUpType is AimConstraint.WorldUpType.ObjectUp or AimConstraint.WorldUpType.ObjectRotationUp &&
                    Moves(aim.worldUpObject)) Reject(aim.worldUpObject);
            }
        }

        internal static void RequireStatic(GameObject root,IEnumerable<Transform> targets,
            IEnumerable<Transform> moving=null)
        {
            var selected=targets.ToHashSet();
            void Check(Transform t)
            {
                for (;t!=null;t=t.parent)
                    if (selected.Contains(t))
                        throw new ArgumentException("shape.scene.skin: use character editing for bound transforms.");
            }
            Transform Owner(Transform node)
            {
                for (;node!=null;node=node.parent)
                    if (selected.Contains(node)) return node;
                return null;
            }
            var trees=LoadedTrees(root);
            RequireConstraintIsolation(trees,moving?.ToHashSet() ?? selected);
            // LOD renderers can be siblings of the group, or live under a different parent.
            foreach (var tree in trees)
            foreach (var group in tree.GetComponentsInChildren<LODGroup>(true))
            {
                var owner=Owner(group.transform);
                foreach (var level in group.GetLODs())
                foreach (var renderer in level.renderers)
                {
                    if (!renderer && !owner) continue;
                    if (!renderer || owner!=Owner(renderer.transform))
                        throw new ArgumentException("shape.scene.lod: select a common parent containing the complete LOD group "+Id(group.transform)+".");
                }
            }
            foreach (var tree in trees)
            foreach (var skin in tree.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                Check(skin.transform);
                Check(skin.rootBone);
                foreach (var bone in skin.bones) Check(bone);
            }
        }

        private static Bounds Measure(Transform part)
        {
            if (part.GetComponentInParent<SkinnedMeshRenderer>()!=null)
                throw new ArgumentException("shape.scene.skin: use a static part.");
            var surfaces=part.GetComponentsInChildren<Renderer>().Where(r=>r.enabled).ToArray();
            if (surfaces.Length==0 || surfaces.Any(r=>r is not MeshRenderer ||
                !r.TryGetComponent<MeshFilter>(out var filter) || filter.sharedMesh==null || filter.sharedMesh.vertexCount==0))
                throw new ArgumentException("shape.scene.layout: expected visible static meshes.");
            var box=surfaces[0].bounds;
            foreach (var s in surfaces) box.Encapsulate(s.bounds);
            if (!float.IsFinite(box.center.sqrMagnitude+box.size.sqrMagnitude))
                throw new ArgumentException("shape.scene.layout: invalid bounds.");
            return box;
        }

        private static int Axis(string key) => key switch { "x"=>0,"y"=>1,"z"=>2,_=>-1 };

        private static string[] Alignment(JToken token,int axis)
        {
            var edges=new string[3];
            if (token==null) return edges;
            if (token is not JObject align || align.Count==0)
                throw new ArgumentException("shape.scene.align: expected one or two transverse axes.");
            foreach (var rule in align.Properties())
            {
                int d=Axis(rule.Name);
                if (d<0 || d==axis || rule.Value.Type!=JTokenType.String ||
                    (string)rule.Value is not ("min" or "center" or "max"))
                    throw new ArgumentException("shape.scene.align: use min, center or max on axes other than the layout axis.");
                edges[d]=(string)rule.Value;
            }
            return edges;
        }

        private static JArray LayoutIds(GameObject root,JObject request,string idKey,string queryKey,out JObject query)
        {
            query=null;
            if (request[queryKey] is not JToken selection) return request[idKey] as JArray;
            if (request[idKey]!=null || selection is not JObject filters || filters["revision"]==null ||
                filters["kind"]?.Type!=JTokenType.String || (string)filters["kind"] is not ("static" or "assembly"))
                throw new ArgumentException("shape.scene.query: supply static or assembly filters and revision instead of "+idKey+".");
            UnityMeshEdit.Fields(filters,"name","exactName","underId","role","kind","active","evidence","visibleFrom","spatial","revision","materialId","expectedCount","centerBox");
            query=(JObject)filters.DeepClone();
            query["limit"]=128;
            var page=Inventory(root,query);
            if ((int?)page["skippedCount"]>0)
                throw new ArgumentException("shape.scene.incomplete: inspect skipped geometry and narrow the query or explicitly select reviewed IDs.");
            if ((int)page["matched"]>128)
                throw new ArgumentException("shape.scene.query: narrow selection to at most 128 targets.");
            if ((string)filters["kind"]=="static" &&
                page["rows"].Any(row=>(bool?)row["leaf"]!=true || row["boundsMin"]==null))
                throw new ArgumentException("shape.scene.query: select visible static leaves only.");
            return new JArray(page["rows"].Select(row=>(string)row["id"]));
        }

        private static void RequireCamera(GameObject root,Camera camera)
        {
            if (!camera || EditorUtility.IsPersistent(camera) || camera.gameObject.scene!=root.scene ||
                (camera.scene.IsValid() && camera.scene!=root.scene))
                throw new ArgumentException("shape.scene.frame: supply a camera in the same loaded scene.");
        }

        /// <summary>
        /// Stage a shot-dependent layout. The trusted, synchronous acceptance check runs once inside
        /// the Undo group. It may read or render the result but must not edit objects or Undo history.
        /// </summary>
        public static JObject PreviewCheckedLayout(GameObject root,JObject request,Camera camera,Func<bool> accept)
        {
            RequireShot(root,request,camera);
            if (accept==null) throw new ArgumentException("shape.scene.frame: specify a read-only acceptance check.");
            return CheckedLayout(root,request,camera,accept,null);
        }

        /// <summary>
        /// Freeze the preview image, reject drift before writing and verify the visible change inside
        /// the Undo group. Capture must synchronously render the current shot without advancing time
        /// or editing the scene and return camera-sized bottom-up pixels. The region uses a top-left origin.
        /// </summary>
        public static JObject PreviewCheckedLayout(GameObject root,JObject request,Camera camera,
            Func<Color32[]> capture,RectInt region,int minChanged,int maxOutside=0,Func<bool> accept=null)
        {
            RequireShot(root,request,camera);
            var frame=new UnityLayoutFrame(camera,capture,region,minChanged,maxOutside);
            return CheckedLayout(root,request,camera,accept,frame);
        }

        private static void RequireShot(GameObject root,JObject request,Camera camera)
        {
            UnityEditPreview.Clear();
            UnityModelEdit.RequireScene(root);
            RequireCamera(root,camera);
            if (request==null || (string)request["action"]!="layout")
                throw new ArgumentException("shape.scene.frame: specify a layout.");
        }

        private static JObject CheckedLayout(GameObject root,JObject request,Camera camera,
            Func<bool> accept,UnityLayoutFrame frame)
        {
            var scene=root.scene;
            var view=camera.worldToCameraMatrix;
            var projection=camera.projectionMatrix;
            var rect=camera.pixelRect;
            var output=camera.targetTexture;
            int mask=camera.cullingMask;
            void CheckShot()
            {
                if (!camera || root.scene!=scene || camera.gameObject.scene!=scene ||
                    (camera.scene.IsValid() && camera.scene!=scene) ||
                    !view.Equals(camera.worldToCameraMatrix) || !projection.Equals(camera.projectionMatrix) ||
                    !rect.Equals(camera.pixelRect) || camera.cullingMask!=mask ||
                    !ReferenceEquals(output,camera.targetTexture) || (!ReferenceEquals(output,null) && !output))
                    throw new InvalidOperationException("shape.scene.frameChanged: preview the current shot again.");
            }
            var preview=Layout(root,request,CheckShot,accept,frame);
            preview["requiresFrameCheck"]=true;
            return preview;
        }

        private static JObject Layout(GameObject root,JObject request,Action checkShot=null,Func<bool> accept=null,
            UnityLayoutFrame imageCheck=null)
        {
            UnityEditPreview.Clear();
            UnityMeshEdit.Fields(request,"action","ids","query","axis","gap","maxDistance","align","avoidIds","avoidQuery","clearance","skipObstacles","keepVisible");
            int axis=Axis((string)request["axis"]);
            var ids=LayoutIds(root,request,"ids","query",out var query);
            if (axis<0 || ids==null || ids.Count is <2 or >128 || ids.Any(i=>i.Type!=JTokenType.String))
                throw new ArgumentException("shape.scene.layout: use axis x/y/z and 2 to 128 disjoint transform IDs.");
            var align=Alignment(request["align"],axis);
            var avoid=LayoutIds(root,request,"avoidIds","avoidQuery",out var avoidQuery);
            if ((request["avoidIds"]!=null || avoidQuery!=null || request["clearance"]!=null) &&
                (avoid==null || avoid.Count is <1 or >128 ||
                 avoid.Any(id=>id.Type!=JTokenType.String || string.IsNullOrWhiteSpace((string)id))))
                throw new ArgumentException("shape.scene.avoid: supply 1 to 128 obstacle IDs when requesting clearance.");
            float clearance=request["clearance"]==null?0:UnityMeshEdit.Number(request["clearance"],0,10000);
            var model=root.GetComponent<UnityShapeModel>();
            Transform Resolve(JToken id)=>UnityModelEdit.Resolve(root,model,(string)id);
            var parts=ids.Select(Resolve).ToArray();
            if (request["keepVisible"] is JToken keep && (keep.Type!=JTokenType.Boolean ||
                (bool)keep && query?["visibleFrom"]==null))
                throw new ArgumentException("shape.scene.sight: keepVisible needs a query with visibleFrom.");
            bool keepVisible=(bool?)request["keepVisible"]==true;
            var eye=keepVisible ? UnityMeshEdit.Vector(query["visibleFrom"]) : Vector3.zero;
            bool leaves=(string)query?["kind"]=="static";
            if (query!=null)
            {
                // A matching parent must never carry unselected descendants along with it.
                if (parts.Any(p=>p==root.transform || leaves && (p.childCount!=0 || !Surface(p,out _))))
                    throw new ArgumentException("shape.scene.query: select visible static leaves only.");
                parts=parts.OrderBy(p=>Measure(p).center[axis]).ToArray();
            }
            var scope=avoid==null?parts:parts.Concat(avoid.Select(Resolve)).ToArray();
            if (scope.Distinct().Count()!=scope.Length || scope.Any(p=>scope.Any(q=>q!=p && p.IsChildOf(q))))
                throw new ArgumentException("shape.scene.overlap: expected independent targets and obstacles.");
            bool distribute=request["gap"]?.Type==JTokenType.String && (string)request["gap"]=="auto";
            if (distribute && parts.Length<3)
                throw new ArgumentException("shape.scene.layout: auto gap needs two endpoints and an interior object.");
            if (request["skipObstacles"] is JToken skip && (skip.Type!=JTokenType.Boolean ||
                (bool)skip && (distribute || avoid==null)))
                throw new ArgumentException("shape.scene.layout: skipObstacles requires avoidIds or avoidQuery and a numeric minimum gap.");
            bool advance=(bool?)request["skipObstacles"]==true;
            var extra=new float[parts.Length];
            float gap=distribute ? 0 : UnityMeshEdit.Number(request["gap"],0,10000);
            int stop=distribute ? parts.Length-1 : parts.Length;
            float limit=request["maxDistance"]==null?100:UnityMeshEdit.Number(request["maxDistance"],0,100000);
            RequireUncontrolled(parts);
            RequireStatic(root,scope,parts.Skip(1).Take(stop-1));
            var boxes=scope.Select(Measure).ToArray();
            // Test final world AABBs only. Contact is allowed at zero clearance, penetration never is.
            int Blocker(Bounds box,out float distance)
            {
                for (int j=parts.Length;j<scope.Length;j++)
                {
                    var separation=UnitySpatialRelations.SignedGap(box,boxes[j]);
                    distance=Vector3.Max(Vector3.zero,separation).magnitude;
                    if ((separation.x<0 && separation.y<0 && separation.z<0) ||
                        (distance<clearance && !Mathf.Approximately(distance,clearance)))
                        return j;
                }
                distance=0;
                return -1;
            }
            void RequireClear(int i,Bounds box)
            {
                int j=Blocker(box,out float distance);
                if (j<0) return;
                var separation=UnitySpatialRelations.SignedGap(box,boxes[j]);
                throw new ArgumentException(FormattableString.Invariant(
                    $"shape.scene.clearance: {Id(parts[i])} too close to {Id(scope[j])}. Gap {distance:R}, required {clearance:R}, overlaps={separation.x<0 && separation.y<0 && separation.z<0}."));
            }
            RequireClear(0,boxes[0]);
            // Match the first world-space box on requested axes. Keep other transverse coordinates fixed.
            float Correction(int i,Bounds current,int d) => align[d] switch
            {
                "min"=>boxes[0].min[d]-current.min[d],
                "center"=>boxes[0].center[d]-current.center[d],
                "max"=>boxes[0].max[d]-current.max[d],
                _=>boxes[i].center[d]-current.center[d]
            };
            if (distribute)
            {
                // Keep both endpoint transforms fixed. Only align the interior objects.
                RequireClear(stop,boxes[stop]);
                double space=(double)boxes[stop].min[axis]-boxes[0].max[axis];
                for (int i=1;i<stop;i++) space-=boxes[i].size[axis];
                gap=(float)(space/stop);
                if (!float.IsFinite(gap) || gap<0 || gap>10000)
                    throw new ArgumentException("shape.scene.layout: insufficient or invalid space between fixed endpoints.");
            }
            var stamps=scope.Select(p=>UnitySelectionStamp.Capture(p.gameObject)).ToArray();
            var next=parts.Select(p=>p.position).ToArray();
            float edge=boxes[0].max[axis];
            var changes=new JArray();
            int inScope=0;
            var destinations=new Bounds[stop];
            for (int i=1;i<stop;i++)
            {
                var delta=Vector3.zero;
                for (int d=0;d<3;d++)
                    delta[d]=d==axis?edge+gap-boxes[i].min[d]:Correction(i,boxes[i],d);
                // Each forward step clears one blocker permanently. Recheck earlier obstacles too.
                if (advance)
                {
                    for (int k=0;k<avoid.Count;k++)
                    {
                        var candidate=boxes[i];
                        candidate.center+=delta;
                        int j=Blocker(candidate,out _);
                        if (j<0) break;
                        float shift=boxes[j].max[axis]+clearance-candidate.min[axis];
                        if (shift<=0) break;
                        // Subtracting world coordinates can round a forward skip back inside
                        // the forbidden gap. Preserve exact placements (and travel limits)
                        // when the requested contact is representable without a round trip.
                        float contact=boxes[j].max[axis]+clearance;
                        var parent=parts[i].parent;
                        bool transformed=parent && (parent.rotation!=Quaternion.identity ||
                            parent.lossyScale!=Vector3.one);
                        if (transformed || (double)contact-boxes[j].max[axis]!=clearance ||
                            boxes[i].min[axis]+(delta[axis]+shift)!=contact)
                        {
                            float magnitude=Mathf.Max(1f,Mathf.Max(Mathf.Abs(contact),Mathf.Abs(boxes[i].center[axis])));
                            float margin=Mathf.Min(0.00005f,magnitude*4.7683716e-7f);
                            var padded=delta;
                            padded[axis]+=shift+margin;
                            if (padded.magnitude<=limit) shift+=margin;
                        }
                        delta[axis]+=shift;
                        extra[i]+=shift;
                    }
                }
                if (!float.IsFinite(delta.sqrMagnitude) || delta.magnitude>limit)
                    throw new ArgumentException("shape.scene.travel: layout exceeds maxDistance.");
                var destination=boxes[i];
                destination.center+=delta;
                float priorEnd = i == 1 ? boxes[0].max[axis] : destinations[i-1].max[axis];
                // A skipped obstacle permits a larger gap, never a smaller one. At
                // distant coordinates round forward by at most 1 mm, then recheck.
                if (advance && extra[i]>0)
                {
                    float actual = destination.min[axis]-priorEnd-gap;
                    if (actual<extra[i]-1e-4f || Blocker(destination,out _)>=0)
                    {
                        var center = destination.center;
                        center[axis] += Mathf.Min(.001f,Mathf.Abs(center[axis])*1.1920929e-7f);
                        float travel = center[axis]-destination.center[axis];
                        var forward = delta;
                        forward[axis]+=travel;
                        if (travel>0 && travel<=.001f && forward.magnitude<=limit)
                        {
                            delta=forward;
                            destination.center=center;
                            actual=destination.min[axis]-priorEnd-gap;
                        }
                    }
                    if (actual>=extra[i] && actual-extra[i]<=.001f) extra[i]=actual;
                }
                if (Mathf.Abs(destination.min[axis]-priorEnd-gap-extra[i])>1e-4f)
                    throw new ArgumentException("shape.scene.precision: requested gap is not representable here. Move the group nearer the world origin or adjust the spacing.");
                for (int d=0;d<3;d++)
                    if (d!=axis && Mathf.Abs(Correction(i,destination,d))>1e-4f)
                        throw new ArgumentException("shape.scene.precision: alignment exceeds world coordinate precision.");
                RequireClear(i,destination);
                next[i]+=delta;
                var frame=parts[i].parent;
                if (frame)
                {
                    // A distant rotated parent can lose more than the commit tolerance
                    // when Unity converts a world position back into local coordinates.
                    var local=frame.InverseTransformPoint(next[i]);
                    var restored=frame.TransformPoint(local);
                    var matrix=frame.localToWorldMatrix;
                    // Mixed axes can cancel even when the position round-trip
                    // happens to look exact. Bound the cancelled contributions
                    // at float precision before trusting a renderer bounds update.
                    for (int row=0;row<3;row++)
                    {
                        float sum=0,absolute=0;
                        for (int col=0;col<3;col++)
                        {
                            float contribution=matrix[row,col]*local[col];
                            sum+=contribution;
                            absolute+=Mathf.Abs(contribution);
                        }
                        if ((absolute-Mathf.Abs(sum))*1.1920929e-7f>1e-4f)
                            throw new ArgumentException("shape.scene.precision: move the rotated parent closer to the group before arranging it.");
                    }
                    if (!((restored-next[i]).sqrMagnitude<=1e-8f))
                        throw new ArgumentException("shape.scene.precision: parent transform cannot represent the target position.");
                }
                destinations[i]=destination;
                int members=Traverse(parts[i].gameObject).Count();
                inScope+=members;
                changes.Add(new JObject { ["id"]=Id(parts[i]),["name"]=parts[i].name,
                    ["members"]=members,["from"]=UnityMeshRegions.Vec(parts[i].position),
                    ["offset"]=delta[axis],["to"]=UnityMeshRegions.Vec(next[i]),["gap"]=gap+extra[i],
                    ["boundsMin"]=UnityMeshRegions.Vec(destination.min),
                    ["boundsMax"]=UnityMeshRegions.Vec(destination.max) });
                if (advance) changes.Last["extraGap"]=extra[i];
                edge=boxes[i].max[axis]+delta[axis];
            }
            if (distribute && Mathf.Abs(boxes[stop].min[axis]-destinations[stop-1].max[axis]-gap)>1e-4f)
                throw new ArgumentException("shape.scene.precision: final endpoint gap exceeds world coordinate precision.");
            JArray CheckSight(bool predict)
            {
                if (!keepVisible) return null;
                var groups=new List<Transform>[parts.Length];
                var offsets=predict ? new Dictionary<Transform,Vector3>() : null;
                for (int i=0;i<parts.Length;i++)
                {
                    var members=leaves ? new List<Transform>{parts[i]} :
                        AssemblyInfo.Read(parts[i],out _)?.surfaces;
                    if (members==null) throw new InvalidOperationException("shape.scene.sight: missing assembly.");
                    groups[i]=members;
                    if (predict)
                        foreach (var member in members) offsets.Add(member,next[i]-parts[i].position);
                }
                var revision=new Hash128();
                var sight=new UnitySceneSight(root,eye,ref revision,offsets);
                var evidence=new JArray();
                for (int i=0;i<parts.Length;i++)
                {
                    if (!sight.Visible(parts[i],groups[i]))
                        throw new InvalidOperationException("shape.scene.occluded: no final sight sample for "+Id(parts[i])+".");
                    var row=new JObject { ["id"]=Id(parts[i]) };
                    sight.Describe(parts[i],row);
                    evidence.Add(row);
                }
                return evidence;
            }
            var sightAfter=CheckSight(true);
            imageCheck?.CapturePreview();
            var preview=JObject.Parse(UnityEditPreview.Stage(root,changes,stop-1,()=>
            {
                UnityModelEdit.RequireScene(root);
                checkShot?.Invoke();
                imageCheck?.VerifyBaseline();
                if (scope.Any(t=>!t || !t.IsChildOf(root.transform)))
                    throw new InvalidOperationException("shape.scene.stale: layout source left the selection.");
                if (query!=null)
                {
                    Inventory(root,query);
                    if (parts.Any(p=>!p || leaves && (p.childCount!=0 || !Surface(p,out _))))
                        throw new InvalidOperationException("shape.scene.changed: refresh the selection.");
                }
                if (avoidQuery!=null) Inventory(root,avoidQuery);
                RequireUncontrolled(parts);
                RequireStatic(root,scope,parts.Skip(1).Take(stop-1));
                for (int i=0;i<scope.Length;i++)
                    if (stamps[i]!=UnitySelectionStamp.Capture(scope[i].gameObject) || !boxes[i].Equals(Measure(scope[i])))
                        throw new InvalidOperationException("shape.scene.stale: layout source changed.");
                UnityModelEdit.Commit(()=>
                {
                    UnityModelEdit.PreservePrefabOwners(parts.Skip(1).Take(stop-1));
                    float end=boxes[0].max[axis];
                    for (int i=1;i<stop;i++)
                    {
                        Undo.RegisterCompleteObjectUndo(parts[i],"Arrange scene assets");
                        parts[i].position=next[i];
                        PrefabUtility.RecordPrefabInstancePropertyModifications(parts[i]);
                        var current=Measure(parts[i]);
                        RequireClear(i,current);
                        if (Mathf.Abs(current.min[axis]-end-gap-extra[i])>1e-4f)
                            throw new InvalidOperationException("shape.scene.layout: requested gap could not be verified.");
                        for (int d=0;d<3;d++)
                            if (d!=axis && Mathf.Abs(Correction(i,current,d))>1e-4f)
                                throw new InvalidOperationException("shape.scene.align: requested alignment could not be verified.");
                        if ((current.min-destinations[i].min).sqrMagnitude>1e-8f ||
                            (current.max-destinations[i].max).sqrMagnitude>1e-8f ||
                            (parts[i].position-next[i]).sqrMagnitude>1e-8f)
                            throw new InvalidOperationException("shape.scene.layout: actual position or bounds differ from preview.");
                        end=current.max[axis];
                    }
                    if (distribute && Mathf.Abs(Measure(parts[stop]).min[axis]-end-gap)>1e-4f)
                        throw new InvalidOperationException("shape.scene.layout: final endpoint gap changed.");
                    CheckSight(false);
                    checkShot?.Invoke();
                    imageCheck?.VerifyResult();
                    if (accept!=null && !accept())
                        throw new InvalidOperationException("shape.scene.rejected: project acceptance failed. Layout reverted.");
                });
                return stop-1;
            }));
            if (keepVisible) preview["sightAfter"]=sightAfter;
            if (imageCheck!=null) preview["frameLimits"]=imageCheck.Limits();
            preview["targetMembers"]=inScope;
            preview["axis"]=request["axis"];
            preview["fixedIds"]=distribute ? new JArray(Id(parts[0]),Id(parts[stop])) : new JArray(Id(parts[0]));
            preview["obstacles"]=new JArray(scope.Skip(parts.Length).Select(Id));
            return preview;
        }
    }
}
