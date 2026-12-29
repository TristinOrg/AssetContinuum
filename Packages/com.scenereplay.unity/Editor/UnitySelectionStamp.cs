using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Editor-local identity and content stamp for read-only previews, including persistent FBX selections.</summary>
    public static class UnitySelectionStamp
    {
        public static string Capture(GameObject root)
        {
            if (root == null) throw new ArgumentException("Select an object or model asset.");
            var state = new State();
            var pending = new Stack<Transform>();
            pending.Push(root.transform);
            int visited = 0;
            while (pending.Count > 0)
            {
                var t = pending.Pop();
                if (++visited + pending.Count + t.childCount > 4096) throw Limit();
                state.Visit(t,true);
                for (int i=t.childCount-1;i>=0;i--) pending.Push(t.GetChild(i));
            }
            return state.Result;
        }

        internal static string MotionContent(AnimationClip clip)
        {
            var state=new State();
            state.Motion(clip);
            return state.Result;
        }

        // Reacquisition compares mesh data across imports. Preview stamps still include live instance IDs.
        internal static string MeshContent(Mesh mesh)
        {
            var state=new State();
            state.GeometryData(mesh);
            return state.Result;
        }

        internal static string SkinContent(Mesh mesh)
        {
            var state=new State();
            state.SkinData(mesh,true);
            return state.Result;
        }

        // Exclude transient instance IDs when comparing a saved part across Editor sessions.
        internal static string CollisionContent(Transform part)
        {
            var state = new State();
            state.Collisions(part, false);
            return state.Result;
        }

        // A preservation check on one mesh must ignore unrelated sibling edits and model metadata.
        internal static string Part(Transform target)
        {
            if (target == null) throw new ArgumentException("Missing part.");
            var state = new State();
            state.Visit(target,false);
            return state.Result;
        }

        private static ArgumentException Limit() =>
            new("shape.stamp.limit: narrow the selection before previewing this operation.");

        private sealed class State
        {
            private Hash128 hash;
            private readonly HashSet<ulong> resources = new();
            private readonly HashSet<ulong> skinData = new();
            private readonly HashSet<string> files = new(StringComparer.Ordinal);
            private readonly MaterialPropertyBlock block = new();
            private long remainingBytes = 256L*1024*1024;
            private int properties = 200000;
            internal string Result => hash.ToString();

            private void Charge(long size)
            {
                if (size < 0 || (remainingBytes -= size) < 0) throw Limit();
            }

            private void Text(string value)
            {
                Charge((long)value.Length*2);
                hash.Append(value.Length);
                hash.Append(value);
            }

            private void Value<T>(T value) where T : unmanaged => hash.Append(ref value);
            private void Identity(Object obj) => UnitySessionId.Append(ref hash, obj);

            private void Asset(string path)
            {
                if (string.IsNullOrEmpty(path) || !files.Add(path)) return;
                if (!path.StartsWith("Assets/",StringComparison.Ordinal) &&
                    !path.StartsWith("Packages/",StringComparison.Ordinal)) return;
                Text(path);
                Value(AssetDatabase.GetAssetDependencyHash(path));
                hash.Append(SelectionStampImports.Revision(path));
            }

            // Always record the reference. Only scan each distinct mesh/material/texture once.
            private bool First(Object obj)
            {
                Identity(obj);
                if (obj == null || !resources.Add(UnitySessionId.Bits(obj))) return false;
                Text(obj.name);
                if (EditorUtility.IsPersistent(obj)) Asset(AssetDatabase.GetAssetPath(obj));
                return true;
            }

            internal void Motion(AnimationClip clip)
            {
                First(clip);
                Value(clip.length);
                Value(clip.frameRate);
                Value(EditorUtility.GetDirtyCount(clip));
                var bindings=AnimationUtility.GetCurveBindings(clip);
                if (bindings.Length>8192) throw Limit();
                int keys=1000000;
                foreach (var binding in bindings)
                {
                    Text(binding.path);
                    Text(binding.type.FullName);
                    Text(binding.propertyName);
                    var curve=AnimationUtility.GetEditorCurve(clip,binding);
                    if (curve==null || (keys-=curve.length)<0) throw Limit();
                    Value((int)curve.preWrapMode);
                    Value((int)curve.postWrapMode);
                    Value(curve.length);
                    foreach (var key in curve.keys)
                    {
                        Value(key.time);
                        Value(key.value);
                        Value(key.inTangent);
                        Value(key.outTangent);
                        Value(key.inWeight);
                        Value(key.outWeight);
                        Value((int)key.weightedMode);
                    }
                }
            }

            internal void Visit(Transform t,bool hierarchy)
            {
                var go = t.gameObject;
                Identity(t);
                Identity(t.parent);
                Value(go.scene.handle);
                hash.Append(t.GetSiblingIndex());
                Text(go.name);
                hash.Append(go.activeSelf ? 1 : 0);
                hash.Append(go.activeInHierarchy ? 1 : 0);
                hash.Append(go.layer);
                Value(t.localPosition);
                // FBX Prefab reload can flip the sign bit of zero without
                // changing the rotation. Retain every nonzero component exactly.
                var rotation=t.localRotation;
                for (int i=0;i<4;i++) if (rotation[i]==0f) rotation[i]=0f;
                Value(rotation);
                Value(t.localScale);
                Value(t.localToWorldMatrix);
                if (t.parent != null) Value(t.parent.localToWorldMatrix);
                if (EditorUtility.IsPersistent(go)) Asset(AssetDatabase.GetAssetPath(go));
                else if (PrefabUtility.IsAnyPrefabInstanceRoot(go))
                    Asset(PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(go));
                var filter = go.GetComponent<MeshFilter>();
                Identity(filter);
                if (filter != null) Geometry(filter.sharedMesh);
                Collisions(t, true);
                var renderer = go.GetComponent<Renderer>();
                Identity(renderer);
                if (renderer != null) Appearance(renderer);
                if (hierarchy)
                {
                    hash.Append(t.childCount);
                    Metadata(go.GetComponent<UnityShapeModel>());
                    Metadata(go.GetComponent<UnitySurfaceBinding>());
                    var animator=go.GetComponent<Animator>();
                    Identity(animator);
                    if (animator!=null)
                    {
                        First(animator.avatar);
                        First(animator.runtimeAnimatorController);
                        hash.Append(animator.enabled ? 1 : 0);
                        hash.Append(animator.applyRootMotion ? 1 : 0);
                        hash.Append((int)animator.cullingMode);
                        hash.Append((int)animator.updateMode);
                    }
                }
            }

            internal void Collisions(Transform part, bool live)
            {
                var colliders = part.GetComponents<Collider>();
                hash.Append(colliders.Length);
                foreach (var c in colliders)
                {
                    if (live)
                    {
                        // Guard pending edits without putting process-local identity in saved bookmarks.
                        Identity(c);
                        Identity(c.sharedMaterial);
                        Value(c.contactOffset);
                    }
                    Text(c.GetType().FullName);
                    hash.Append(c.enabled ? 1 : 0);
                    hash.Append(c.isTrigger ? 1 : 0);
                    switch (c)
                    {
                        case BoxCollider box:
                            Value(box.center);
                            Value(box.size);
                            break;
                        case SphereCollider sphere:
                            Value(sphere.center);
                            Value(sphere.radius);
                            break;
                        case CapsuleCollider capsule:
                            Value(capsule.center);
                            Value(capsule.radius);
                            Value(capsule.height);
                            hash.Append(capsule.direction);
                            break;
                        case MeshCollider mesh:
                            hash.Append(mesh.convex ? 1 : 0);
                            hash.Append((int)mesh.cookingOptions);
                            if (live) Geometry(mesh.sharedMesh);
                            else
                            {
                                hash.Append(mesh.sharedMesh ? 1 : 0);
                                if (mesh.sharedMesh) GeometryData(mesh.sharedMesh);
                            }
                            break;
                    }
                }
            }

            private void Metadata(MonoBehaviour component)
            {
                Identity(component);
                if (component != null) Text(JsonUtility.ToJson(component));
            }

            private void Geometry(Mesh mesh)
            {
                if (First(mesh)) GeometryData(mesh);
            }

            internal void GeometryData(Mesh mesh)
            {
                if (mesh.subMeshCount>1024 || mesh.vertexCount>4000000) throw Limit();
                Value(mesh.bounds);
                hash.Append(mesh.vertexCount);
                hash.Append(mesh.GetVertexAttributes());
                hash.Append(mesh.subMeshCount);
                for (int i=0;i<mesh.subMeshCount;i++) Value(mesh.GetSubMesh(i));
                // Editor read-only views include non-readable FBX data without changing importer settings.
                using var snapshot = MeshUtility.AcquireReadOnlyMeshData(mesh);
                var data = snapshot[0];
                hash.Append(data.vertexBufferCount);
                for (int i=0;i<data.vertexBufferCount;i++)
                {
                    var bytes = data.GetVertexData<byte>(i);
                    Charge(bytes.Length);
                    hash.Append(bytes.Length);
                    if (bytes.Length>0) hash.Append(bytes);
                }
                hash.Append((int)data.indexFormat);
                var indices = data.GetIndexData<byte>();
                Charge(indices.Length);
                hash.Append(indices.Length);
                if (indices.Length>0) hash.Append(indices);
            }

            private void Skin(SkinnedMeshRenderer skin)
            {
                Identity(skin.rootBone);
                // The localBounds getter can resolve a dirty AABB and leave a Prefab override
                // when an unrelated import flushes pending changes. Inspect the serialized state.
                using (var serialized=new SerializedObject(skin))
                {
                    var bounds=serialized.FindProperty("m_AABB");
                    Value(bounds!=null ? bounds.boundsValue : skin.localBounds);
                    hash.Append(serialized.FindProperty("m_DirtyAABB")?.boolValue==true ? 1 : 0);
                }
                hash.Append((int)skin.quality);
                hash.Append(skin.updateWhenOffscreen ? 1 : 0);
                var bones=skin.bones;
                if (bones.Length>4096) throw Limit();
                hash.Append(bones.Length);
                foreach (var bone in bones)
                {
                    Identity(bone);
                    if (bone!=null) Value(bone.localToWorldMatrix);
                }
                var mesh=skin.sharedMesh;
                bool first=mesh!=null && skinData.Add(UnitySessionId.Bits(mesh));
                Geometry(mesh);
                if (mesh==null) return;
                if (mesh.blendShapeCount>1024) throw Limit();
                hash.Append(mesh.blendShapeCount);
                for (int i=0;i<mesh.blendShapeCount;i++) hash.Append(skin.GetBlendShapeWeight(i));
                if (first) SkinData(mesh);
            }

            internal void SkinData(Mesh mesh,bool includeCount=false)
            {
                if (mesh.blendShapeCount>1024) throw Limit();
                if (includeCount) hash.Append(mesh.blendShapeCount);
                // Bind poses, influences beyond four and morph deltas are not in the normal vertex streams.
                var poses=mesh.bindposes;
                Charge(64L*poses.Length);
                hash.Append(poses.Length);
                foreach (var pose in poses) Value(pose);
                if (poses.Length>0)
                {
                    var weights=mesh.GetAllBoneWeights();
                    var lengths=mesh.GetBonesPerVertex();
                    Charge(8L*weights.Length+lengths.Length);
                    if (weights.Length>0) hash.Append(weights);
                    if (lengths.Length>0) hash.Append(lengths);
                }
                if (mesh.blendShapeCount==0) return;
                int n=mesh.vertexCount;
                Charge(36L*n);
                var points=new Vector3[n];
                var normals=new Vector3[n];
                var tangents=new Vector3[n];
                for (int i=0;i<mesh.blendShapeCount;i++)
                {
                    Text(mesh.GetBlendShapeName(i));
                    int count=mesh.GetBlendShapeFrameCount(i);
                    hash.Append(count);
                    for (int frame=0;frame<count;frame++)
                    {
                        Charge(36L*n);
                        hash.Append(mesh.GetBlendShapeFrameWeight(i,frame));
                        mesh.GetBlendShapeFrameVertices(i,frame,points,normals,tangents);
                        hash.Append(points);
                        hash.Append(normals);
                        hash.Append(tangents);
                    }
                }
            }

            private void Image(Texture image)
            {
                if (!First(image)) return;
                Value(image.updateCount);
                Value(image.imageContentsHash);
            }

            private void Override(int id)
            {
                if (!block.HasProperty(id)) return;
                hash.Append(id);
                if (block.HasFloat(id)) hash.Append(block.GetFloat(id));
                else if (block.HasInteger(id)) hash.Append(block.GetInteger(id));
                else if (block.HasVector(id)) Value(block.GetVector(id));
                else if (block.HasMatrix(id)) Value(block.GetMatrix(id));
                else if (block.HasTexture(id)) Image(block.GetTexture(id));
            }

            private void Overrides(Shader shader)
            {
                hash.Append(block.isEmpty ? 0 : 1);
                if (block.isEmpty) return;
                Override(Shader.PropertyToID("_Color"));
                Override(Shader.PropertyToID("_BaseColor"));
                if (shader == null) return;
                int count = shader.GetPropertyCount();
                if ((properties -= count)<0) throw Limit();
                for (int i=0;i<count;i++) Override(shader.GetPropertyNameId(i));
            }

            private void Appearance(Renderer renderer)
            {
                hash.Append(renderer.enabled ? 1 : 0);
                hash.Append(renderer.forceRenderingOff ? 1 : 0);
                hash.Append((int)renderer.shadowCastingMode);
                hash.Append(renderer.receiveShadows ? 1 : 0);
                hash.Append(unchecked((int)renderer.renderingLayerMask));
                Identity(renderer.probeAnchor);
                if (renderer is SkinnedMeshRenderer skin) Skin(skin);
                if (renderer is MeshRenderer surface) Geometry(surface.additionalVertexStreams);
                var materials = renderer.sharedMaterials;
                if (materials.Length>1024 || (properties -= materials.Length)<0) throw Limit();
                hash.Append(materials.Length);
                bool overrides = renderer.HasPropertyBlock();
                hash.Append(overrides ? 1 : 0);
                if (overrides && materials.Length==0) { renderer.GetPropertyBlock(block); Overrides(null); }
                for (int slot=0;slot<materials.Length;slot++)
                {
                    var material = materials[slot];
                    var shader = material == null ? null : material.shader;
                    if (First(material))
                    {
                        First(shader);
                        // Reading a texture can migrate a legacy Standard material and dirty its asset.
                        // Trigger lazy shader initialization only on an expendable copy.
                        var view=EditorUtility.IsPersistent(material) ? new Material(material) : material;
                        try
                        {
                            foreach (int id in view.GetTexturePropertyNameIDs()) Image(view.GetTexture(id));
                        }
                        finally
                        {
                            if (view!=material) Object.DestroyImmediate(view);
                        }
                        Value(material.ComputeCRC());
                    }
                    if (!overrides) continue;
                    renderer.GetPropertyBlock(block);
                    Overrides(shader);
                    renderer.GetPropertyBlock(block,slot);
                    Overrides(shader);
                }
            }
        }
    }

    // Track only observed paths. A force-reimport can preserve both the dependency hash and object IDs.
    internal sealed class SelectionStampImports : AssetPostprocessor
    {
        private static readonly Dictionary<string,int> revisions = new(StringComparer.Ordinal);
        internal static int Revision(string path)
        {
            if (revisions.TryGetValue(path,out int revision)) return revision;
            if (revisions.Count>=32768) throw new ArgumentException("shape.stamp.limit: too many observed assets.");
            return revisions[path] = 0;
        }

        private static void OnPostprocessAllAssets(string[] imported,string[] deleted,string[] moved,string[] oldPaths)
        {
            foreach (var paths in new[] { imported,deleted,moved,oldPaths })
                foreach (var path in paths)
                    if (revisions.TryGetValue(path,out int prior)) revisions[path] = prior+1;
        }
    }
}
