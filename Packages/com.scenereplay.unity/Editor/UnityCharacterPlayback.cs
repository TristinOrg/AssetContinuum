using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using UnityEngine.SceneManagement;
using Object=UnityEngine.Object;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Play trusted assets in a disposable Play Mode scene. Each clip gets fresh copies.
    /// Dispose to cancel. Does not enter Play Mode, save scenes, or change source assets.</summary>
    public sealed class UnityCharacterPlayback : IDisposable
    {
        public sealed class Subject
        {
            internal readonly GameObject prefab;
            internal readonly string target,blocker;
            internal readonly int slot,blockerSlot;
            internal readonly int[] tips;
            internal bool WholeBody=>target==null;

            /// <summary>Monitor all supported body regions instead of one explicit pair.</summary>
            public Subject(GameObject prefab)
            {
                if (!prefab || !EditorUtility.IsPersistent(prefab) || prefab.transform.parent ||
                    !PrefabUtility.IsPartOfPrefabAsset(prefab))
                    throw new ArgumentException("Expected a top-level character asset.");
                this.prefab=prefab;
            }

            public Subject(GameObject prefab,string target,int slot,string blocker,int blockerSlot,int[] tips=null)
                : this(prefab)
            {
                if (string.IsNullOrEmpty(target) ||
                    string.IsNullOrEmpty(blocker) || slot<0 || blockerSlot<0)
                    throw new ArgumentException("Expected a prefab asset and two renderer paths with submesh indices.");
                this.target=target;
                this.slot=slot;
                this.blocker=blocker;
                this.blockerSlot=blockerSlot;
                this.tips=tips?.ToArray();
            }
        }

        private sealed class Player
        {
            internal GameObject copy;
            internal AnimationClipPlayable playable;
            internal UnityCharacterRegression take;
            internal UnityCharacterBodyScan body;
            internal Transform head;
            internal SkinnedMeshRenderer target,blocker;
            internal Subject source;
            private Animator animator;
            private Avatar avatar;
            private AnimationPlayableOutput output;
            private Transform[] joints;
            private Quaternion[] initial;
            private bool moved;

            internal void Bind(Subject subject,PlayableGraph graph,AnimationClip clip,int count,int fps)
            {
                source=subject;
                copy=Object.Instantiate(subject.prefab,Vector3.zero,Quaternion.identity);
                var animator=this.animator=copy.GetComponentsInChildren<Animator>().SingleOrDefault(a=>a.isActiveAndEnabled);
                if (!animator || !animator.isHuman || !clip.humanMotion)
                    throw new ArgumentException("Playback requires a Humanoid clip and one active Humanoid Animator.");
                // Only trusted prefabs belong in this sandbox. Scripts such as secondary motion
                // still run, but the two copies must not drive each other through physics or events.
                foreach (var collider in copy.GetComponentsInChildren<Collider>(true)) collider.enabled=false;
                foreach (var body in copy.GetComponentsInChildren<Rigidbody>(true)) body.isKinematic=true;
                animator.fireEvents=false;
                animator.runtimeAnimatorController=null;
                animator.cullingMode=AnimatorCullingMode.AlwaysAnimate;
                avatar=animator.avatar;
                joints=Enumerable.Range(0,(int)HumanBodyBones.LastBone)
                    .Select(i=>animator.GetBoneTransform((HumanBodyBones)i)).Where(j=>j).ToArray();
                head=animator.GetBoneTransform(HumanBodyBones.Head);
                var skins=copy.GetComponentsInChildren<SkinnedMeshRenderer>();
                SkinnedMeshRenderer Find(string path)
                {
                    var found=skins.Where(s=>s.enabled && !s.forceRenderingOff &&
                        (s.transform==copy.transform ? "." : AnimationUtility.CalculateTransformPath(s.transform,copy.transform))==path).ToArray();
                    if (found.Length!=1) throw new ArgumentException("Expected one visible skinned renderer at "+path);
                    found[0].updateWhenOffscreen=true;
                    return found[0];
                }
                if (subject.WholeBody)
                {
                    foreach (var skin in skins) skin.updateWhenOffscreen=true;
                    body=new UnityCharacterBodyScan(clip.name,count,fps);
                }
                else
                {
                    target=Find(subject.target);
                    blocker=Find(subject.blocker);
                }
                playable=AnimationClipPlayable.Create(graph,clip);
                output=AnimationPlayableOutput.Create(graph,"Character",animator);
                output.SetSourcePlayable(playable);
                take=new UnityCharacterRegression(clip.name,count,fps,clip.length);
            }

            internal void Sample(int frame,bool coverage,bool last)
            {
                if (!animator || !animator.isActiveAndEnabled || animator.avatar!=avatar ||
                    animator.runtimeAnimatorController || output.GetTarget()!=animator || !playable.IsValid())
                    throw new InvalidOperationException("Lost the monitored Animator or clip output.");
                if (frame==0) initial=joints.Select(j=>j.localRotation).ToArray();
                else if (!moved) moved=joints.Where((j,i)=>Quaternion.Angle(initial[i],j.localRotation)>.05f).Any();
                if (last && !moved)
                    throw new InvalidOperationException("No Humanoid joint rotation observed. Cannot verify playback.");
                if (body!=null)
                {
                    if (Math.Abs(playable.GetTime()-take.Seconds(frame))>1e-5)
                        throw new InvalidOperationException("Unexpected body sample time.");
                    body.Sample(copy,frame);
                    return;
                }
                if (!target || !blocker || !target.gameObject.activeInHierarchy ||
                    !blocker.gameObject.activeInHierarchy || !target.enabled || !blocker.enabled ||
                    target.forceRenderingOff || blocker.forceRenderingOff)
                    throw new InvalidOperationException("A monitored surface was disabled during playback.");
                take.Sample(frame,target,source.slot,blocker,source.blockerSlot,head,source.tips,coverage,
                    (float)playable.GetTime());
            }
        }

        private static UnityCharacterPlayback running;
        private PlayableGraph graph;
        private Player left,right;
        private readonly float priorDelta;
        private readonly float expectedDelta;
        private readonly IEnumerator<int> steps;
        private readonly Action<JArray> complete;
        private readonly Action<Exception> failure;
        private readonly JArray results=new();
        private int lastFrame=-1;

        public int CompletedClips=>results.Count;
        public int CompletedFrames { get; private set; }
        public bool IsRunning=>running==this;

        /// <summary>Optional screenshot hook after measuring a pair. Do not retain or modify these copies.</summary>
        public event Action<GameObject,GameObject,AnimationClip,int> Sampled;

        /// <summary>Run 1..32 full clips in sync with LateUpdate. Only one scan may own the frame clock.</summary>
        public static UnityCharacterPlayback Start(Subject baseline,Subject candidate,AnimationClip[] clips,
            Action<JArray> complete,Action<Exception> failure,int fps=30,bool coverage=true,
            float maxCoverageIncrease=.05f,float maxTipStep=.05f,int warmupFrames=15,bool requireClear=false)
        {
            if (!Application.isPlaying || !EditorApplication.isPlayingOrWillChangePlaymode ||
                running!=null || Time.timeScale!=1 || EditorApplication.isPaused)
                throw new InvalidOperationException("Use an idle disposable Play Mode scene at normal speed.");
            if (SceneManager.sceneCount!=1 || SceneManager.GetActiveScene().rootCount!=0)
                throw new InvalidOperationException("Use one empty Play Mode scene with trusted character assets.");
            if (baseline==null || candidate==null || baseline.WholeBody!=candidate.WholeBody ||
                (baseline.tips==null)!=(candidate.tips==null) ||
                complete==null || failure==null || clips==null || clips.Length is <1 or >32 ||
                fps is <1 or >120 || warmupFrames is <0 or >240 ||
                clips.Any(c=>!c || !c.humanMotion || !float.IsFinite(c.length) || c.length<=0 || c.length*fps>65535) ||
                !float.IsFinite(maxCoverageIncrease) || maxCoverageIncrease<0 || maxCoverageIncrease>1 ||
                !float.IsFinite(maxTipStep) || maxTipStep<0)
                throw new ArgumentException("Provide compatible subjects, Humanoid clips, callbacks and bounded scan settings.");
            return running=new UnityCharacterPlayback(baseline,candidate,clips.ToArray(),complete,failure,
                fps,coverage,maxCoverageIncrease,maxTipStep,warmupFrames,requireClear);
        }

        private UnityCharacterPlayback(Subject baseline,Subject candidate,AnimationClip[] clips,
            Action<JArray> complete,Action<Exception> failure,int fps,bool coverage,
            float maxCoverageIncrease,float maxTipStep,int warmupFrames,bool requireClear)
        {
            this.complete=complete;
            this.failure=failure;
            priorDelta=Time.captureDeltaTime;
            Time.captureFramerate=fps;
            expectedDelta=Time.captureDeltaTime;
            steps=Scan().GetEnumerator();
            EditorApplication.update+=Tick;
            EditorApplication.playModeStateChanged+=OnState;
            AssemblyReloadEvents.beforeAssemblyReload+=Dispose;

            IEnumerable<int> Scan()
            {
                foreach (var clip in clips)
                {
                    int count=1+Math.Max(1,(int)Math.Ceiling((double)clip.length*fps-.00005));
                    graph=PlayableGraph.Create("SceneReplay character regression");
                    graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                    left=new Player();
                    right=new Player();
                    left.Bind(baseline,graph,clip,count,fps);
                    right.Bind(candidate,graph,clip,count,fps);
                    graph.Play();
                    for (int i=-warmupFrames;i<count;i++)
                    {
                        float time=left.take.Seconds(Math.Max(0,i));
                        left.playable.SetTime(time);
                        right.playable.SetTime(time);
                        graph.Evaluate(0);
                        yield return i;
                        if (i<0) continue;
                        left.Sample(i,coverage,i==count-1);
                        right.Sample(i,coverage,i==count-1);
                        CompletedFrames++;
                        Sampled?.Invoke(left.copy,right.copy,clip,i);
                    }
                    results.Add(baseline.WholeBody
                        ? UnityCharacterBodyScan.Compare(left.body,right.body,requireClear)
                        : UnityCharacterRegression.Compare(left.take,right.take,maxCoverageIncrease,maxTipStep,requireClear));
                    Release();
                    yield return count;
                }
            }
        }

        private void Tick()
        {
            if (!IsRunning || lastFrame==Time.frameCount) return;
            try
            {
                if (Time.timeScale!=1 || Time.captureDeltaTime!=expectedDelta ||
                    lastFrame>=0 && (Time.frameCount!=lastFrame+1 || !Mathf.Approximately(Time.deltaTime,expectedDelta)))
                    throw new InvalidOperationException("Frame clock changed or a simulation frame was skipped.");
                lastFrame=Time.frameCount;
                if (steps.MoveNext() || !IsRunning) return;
            }
            catch (Exception e)
            {
                Dispose();
                failure(e);
                return;
            }
            Dispose();
            complete(results);
        }

        private void OnState(PlayModeStateChange state)
        {
            if (state==PlayModeStateChange.ExitingPlayMode) Dispose();
        }

        private void Release()
        {
            if (graph.IsValid()) graph.Destroy();
            if (left?.copy) Object.Destroy(left.copy);
            if (right?.copy) Object.Destroy(right.copy);
            left=right=null;
        }

        public void Dispose()
        {
            if (running!=this) return;
            running=null;
            EditorApplication.update-=Tick;
            EditorApplication.playModeStateChanged-=OnState;
            AssemblyReloadEvents.beforeAssemblyReload-=Dispose;
            Time.captureDeltaTime=priorDelta;
            Sampled=null;
            steps.Dispose();
            Release();
        }
    }
}
