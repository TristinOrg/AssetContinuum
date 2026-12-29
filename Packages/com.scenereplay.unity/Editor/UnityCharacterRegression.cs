using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>One complete, ordered take. The caller drives animation and secondary
    /// motion, then samples the evaluated pose at each requested time, including both ends.</summary>
    public sealed class UnityCharacterRegression
    {
        private static ArgumentException Invalid(string message)=>new("shape.character.regression: "+message);

        private readonly struct Side
        {
            internal readonly int covered,samples;
            internal double Ratio=>(double)covered/samples;
            internal Side(JToken value)
            {
                covered=(int)value["covered"];
                samples=(int)value["samples"];
            }
        }

        private struct Frame
        {
            internal bool contact;
            internal Side negative,positive;
            internal float displacement,step;
            internal int vertex,stepVertex;
        }

        private readonly string clip;
        private readonly float rate,duration;
        private readonly Frame[] frames;
        private int next;
        private (SkinnedMeshRenderer target,int slot,Mesh mesh,SkinnedMeshRenderer blocker,int blockerSlot,
            Mesh blockerMesh,Transform head,bool coverage) source;
        private int[] ids;
        private Vector3[] initial,previous,buffer;

        public UnityCharacterRegression(string clip,int frameCount,float frameRate,float? duration=null)
        {
            if (string.IsNullOrWhiteSpace(clip) || clip.Length>512 || frameCount is <2 or >65536 ||
                !float.IsFinite(frameRate) || frameRate<=0)
                throw Invalid("expected a clip identifier, 2..65536 frames and a positive finite frame rate.");
            this.duration=duration ?? (frameCount-1)/frameRate;
            // Match UnityCharacterMotion's inclusive scan, including a partial final interval.
            if (!float.IsFinite(this.duration) || this.duration<=0 ||
                duration.HasValue && Math.Max(1,Math.Ceiling((double)this.duration*frameRate-.00005))!=frameCount-1)
                throw Invalid("duration does not match the inclusive frame count and frame rate.");
            this.clip=clip;
            rate=frameRate;
            frames=new Frame[frameCount];
        }

        public float Seconds(int frame)
        {
            if (frame<0 || frame>=frames.Length) throw Invalid("frame outside clip.");
            return frame==frames.Length-1 ? duration : frame/rate;
        }

        /// <summary>Tips are distinct vertex indices on the blocker submesh, fixed within a take.
        /// Omit on both takes to skip tip motion. Pass the actual evaluated seconds when available.</summary>
        public void Sample(int frame,SkinnedMeshRenderer target,int slot,SkinnedMeshRenderer blocker,
            int blockerSlot,Transform head,int[] tips=null,bool coverage=true,float? seconds=null)
        {
            float time=Seconds(frame);
            if (frame!=next || seconds.HasValue && (!float.IsFinite(seconds.Value) ||
                Math.Abs(seconds.Value-time)>Math.Min(.00001f,.1f/rate)))
                throw Invalid($"expected frame {next} on the declared clip time base.");
            if (!target || !blocker || !head || !target.sharedMesh || !blocker.sharedMesh)
                throw Invalid("expected two skinned surfaces and an observation frame.");
            var current=(target,slot,target.sharedMesh,blocker,blockerSlot,blocker.sharedMesh,head,coverage);
            if (frame==0)
            {
                if (tips!=null)
                {
                    var mesh=blocker.sharedMesh;
                    if (tips.Length is <1 or >4096 || tips.Distinct().Count()!=tips.Length ||
                        blockerSlot<0 || blockerSlot>=mesh.subMeshCount ||
                        mesh.GetTopology(blockerSlot)!=MeshTopology.Triangles || mesh.GetIndexCount(blockerSlot)>300000 ||
                        !mesh.GetTriangles(blockerSlot).ToHashSet().IsSupersetOf(tips))
                        throw Invalid("provide 1..4096 unique blocker submesh vertex indices or omit tips.");
                }
                source=current;
                ids=tips?.ToArray();
                buffer=ids==null ? null : new Vector3[ids.Length];
            }
            else if (source!=current || (tips==null)!=(ids==null) || ids!=null && !ids.SequenceEqual(tips))
                throw Invalid("keep both surfaces, frame, coverage and ordered tip selection fixed within a take.");

            var result=UnityCharacterContacts.MeasureFrame(target,slot,blocker,blockerSlot,head,coverage,ids,buffer);
            var row=new Frame { contact=(bool)result["intersects"] };
            if (coverage)
            {
                row.negative=new Side(result["negativeX"]);
                row.positive=new Side(result["positiveX"]);
            }
            if (ids!=null)
            {
                if (frame==0)
                {
                    initial=buffer.ToArray();
                    previous=new Vector3[ids.Length];
                }
                for (int i=0;i<ids.Length;i++)
                {
                    float d=Vector3.Distance(buffer[i],initial[i]);
                    float step=frame==0 ? 0 : Vector3.Distance(buffer[i],previous[i]);
                    if (!float.IsFinite(d) || !float.IsFinite(step)) throw Invalid("invalid posed tip displacement.");
                    if (i==0 || d>row.displacement) (row.displacement,row.vertex)=(d,ids[i]);
                    if (i==0 || step>row.step) (row.step,row.stepVertex)=(step,ids[i]);
                }
                (previous,buffer)=(buffer,previous);
            }
            frames[next++]=row;
        }

        private JObject Summary()
        {
            JObject Coverage(bool positive)
            {
                int covered=0,samples=0,peakFrame=-1;
                double peak=-1;
                for (int i=0;i<frames.Length;i++)
                {
                    var side=positive ? frames[i].positive : frames[i].negative;
                    if (side.samples==0) continue;
                    samples+=side.samples;
                    covered+=side.covered;
                    if (side.Ratio>peak) (peak,peakFrame)=(side.Ratio,i);
                }
                return samples==0 ? null : new JObject { ["covered"]=covered,["samples"]=samples,
                    ["ratio"]=(double)covered/samples,["peak"]=peak,["peakFrame"]=peakFrame };
            }
            JObject tips=null;
            if (ids!=null)
            {
                int peak=0,step=1;
                for (int i=1;i<frames.Length;i++)
                {
                    if (frames[i].displacement>frames[peak].displacement) peak=i;
                    if (frames[i].step>frames[step].step) step=i;
                }
                tips=new JObject { ["count"]=ids.Length,["peakDisplacement"]=frames[peak].displacement,
                    ["peakFrame"]=peak,["vertex"]=frames[peak].vertex,["peakStep"]=frames[step].step,
                    ["stepFrame"]=step,["stepVertex"]=frames[step].stepVertex };
            }
            return new JObject { ["contactFrames"]=frames.Count(f=>f.contact),
                ["firstContactFrame"]=Array.FindIndex(frames,f=>f.contact),
                ["negativeX"]=Coverage(false),["positiveX"]=Coverage(true),["tips"]=tips };
        }

        /// <summary>Compare corresponding frames. A side's coverage is the fraction of its indexed
        /// target samples blocked from +Z. Tip distances use world units with head translation and
        /// rotation removed. The absolute step limit applies to the candidate even if both jumped.</summary>
        public static JObject Compare(UnityCharacterRegression baseline,UnityCharacterRegression candidate,
            float maxCoverageIncrease=.05f,float maxTipStep=.05f,bool requireClear=false)
        {
            if (baseline==null || candidate==null || baseline.next!=baseline.frames.Length ||
                candidate.next!=candidate.frames.Length || baseline.clip!=candidate.clip ||
                baseline.next!=candidate.next || baseline.rate!=candidate.rate || baseline.duration!=candidate.duration)
                throw Invalid("compare two complete takes of the same clip, duration, count and frame rate.");
            if (baseline.source.coverage!=candidate.source.coverage || (baseline.ids==null)!=(candidate.ids==null))
                throw Invalid("use the same coverage and tip checks on both takes.");
            if (!float.IsFinite(maxCoverageIncrease) || maxCoverageIncrease<0 || maxCoverageIncrease>1 ||
                !float.IsFinite(maxTipStep) || maxTipStep<0) throw Invalid("expected a coverage fraction and a nonnegative step limit.");

            int contacts=0,existing=0,occluded=0,negative=0,positive=0,jumps=0;
            var issues=new JArray();
            for (int i=0;i<candidate.next;i++)
            {
                var a=baseline.frames[i];
                var b=candidate.frames[i];
                // Keep the earliest examples of each kind so long contact runs cannot hide late failures.
                void Add(JObject issue)
                {
                    issue["frame"]=i;
                    issue["seconds"]=candidate.Seconds(i);
                    issues.Add(issue);
                }
                bool Check(Side before,Side after,string side,ref int failures)
                {
                    if ((before.samples==0)!=(after.samples==0))
                        throw Invalid($"missing {side} coverage samples in one take at frame {i}.");
                    if (before.samples==0 || (float)(after.Ratio-before.Ratio)<=maxCoverageIncrease) return false;
                    if (++failures<=8) Add(new JObject { ["kind"]="coverageIncrease",["side"]=side,
                        ["baseline"]=before.Ratio,["candidate"]=after.Ratio });
                    return true;
                }
                if (b.contact && !a.contact && ++contacts<=8) Add(new JObject { ["kind"]="newContact" });
                if (b.contact && a.contact && ++existing<=8 && requireClear)
                    Add(new JObject { ["kind"]="existingContact" });
                bool left=Check(a.negative,b.negative,"negativeX",ref negative);
                bool right=Check(a.positive,b.positive,"positiveX",ref positive);
                if (left || right) occluded++;
                if (b.step>maxTipStep && ++jumps<=8) Add(new JObject { ["kind"]="tipJump",
                    ["baseline"]=a.step,["candidate"]=b.step,["vertex"]=b.stepVertex });
            }
            return new JObject {
                ["clip"]=candidate.clip,["frameCount"]=candidate.next,["frameRate"]=candidate.rate,
                ["duration"]=candidate.duration,["coverageChecked"]=candidate.source.coverage,["tipsChecked"]=candidate.ids!=null,
                ["maxCoverageIncrease"]=maxCoverageIncrease,["maxTipStep"]=maxTipStep,
                ["baseline"]=baseline.Summary(),["candidate"]=candidate.Summary(),
                ["newContactFrames"]=contacts,["coverageRegressionFrames"]=occluded,["tipJumpFrames"]=jumps,
                ["requireClear"]=requireClear,["contactFree"]=contacts+existing==0,
                ["passed"]=contacts+occluded+jumps==0 && (!requireClear || existing==0),["issues"]=issues,
                ["issuesOmitted"]=contacts+negative+positive+jumps+(requireClear ? existing : 0)-issues.Count
            };
        }
    }
}
