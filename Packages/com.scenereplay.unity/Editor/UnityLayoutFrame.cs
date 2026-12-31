using System;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    // The project may reuse one mutable readback buffer for every capture.
    internal sealed class UnityLayoutFrame
    {
        private readonly Func<Color32[]> capture;
        private readonly int width,height,minChanged,maxOutside;
        private readonly RectInt region;
        private Color32[] preview,before;

        internal UnityLayoutFrame(Camera camera,Func<Color32[]> capture,RectInt region,int minChanged,int maxOutside)
        {
            width=camera.pixelWidth;
            height=camera.pixelHeight;
            if (capture==null || width is <1 or >4096 || height is <1 or >4096 ||
                region.width<1 || region.height<1 || region.x<0 || region.y<0 ||
                region.width>width-region.x || region.height>height-region.y ||
                minChanged<1 || minChanged>region.width*region.height ||
                maxOutside<0 || maxOutside>width*height-region.width*region.height)
                throw new ArgumentException("shape.scene.frame: supply a capture, a valid pixel region and change budgets.");
            this.capture=capture;
            this.region=region;
            this.minChanged=minChanged;
            this.maxOutside=maxOutside;
        }

        internal JObject Limits()=>new()
        {
            ["width"]=width, ["height"]=height, ["channelThreshold"]=UnityVisualReference.ChannelThreshold,
            ["rect"]=new JArray(region.x,region.y,region.width,region.height),
            ["minChanged"]=minChanged, ["maxOutside"]=maxOutside
        };

        private Color32[] Read()
        {
            var pixels=capture();
            if (pixels==null || pixels.Length!=width*height)
                throw new InvalidOperationException($"shape.scene.frame: expected {width} by {height} pixels.");
            return pixels;
        }

        internal void CapturePreview()=>preview=(Color32[])Read().Clone();

        internal void VerifyBaseline()
        {
            before=(Color32[])Read().Clone();
            for (int i=0;i<before.Length;i++)
                if (UnityVisualReference.RgbChanged(preview[i],before[i]))
                    throw new InvalidOperationException($"shape.scene.frameChanged: pixel ({i%width},{height-1-i/width}) changed before layout. Preview again.");
        }

        internal void VerifyResult()
        {
            var current=Read();
            int inside=0,outside=0;
            for (int i=0;i<current.Length;i++)
            {
                // Require evidence against both frames inside. Protect against cumulative drift outside.
                bool edited=UnityVisualReference.RgbChanged(before[i],current[i]);
                bool differs=UnityVisualReference.RgbChanged(preview[i],current[i]);
                if (!edited && !differs) continue;
                if (!region.Contains(new Vector2Int(i%width,height-1-i/width))) outside++;
                else if (edited && differs) inside++;
            }
            if (inside<minChanged || outside>maxOutside)
                throw new InvalidOperationException($"shape.scene.rejected: {inside} changed pixels inside (minimum {minChanged}), {outside} outside (maximum {maxOutside}). Layout reverted.");
        }
    }
}
