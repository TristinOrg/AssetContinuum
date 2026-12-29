using System;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    /// <summary>Reads visible clothing proportions from a centered, full-length front view on a
    /// smooth or transparent background. Leave clear side margins and separate the forearms
    /// from the waist. This does not measure depth or distinguish clothing from skin.</summary>
    public static class CharacterSilhouette
    {
        /// <summary>Select a candidate only if mean absolute width error improves and every
        /// view stays within the given normalized tolerance. Returns -1 to keep the original.</summary>
        public static int ChooseCrown(float[][] reference,float[][] original,float[][][] candidates,float tolerance=0)
        {
            if (!float.IsFinite(tolerance) || tolerance<0 || tolerance>.01f ||
                candidates==null || candidates.Length==0 || candidates.Length>64)
                throw new ArgumentException("Supply 1–64 candidates and a tolerance up to 1% of stature.");
            int choice=-1;
            float best=0;
            for (int i=0;i<candidates.Length;i++)
            {
                var d=CrownErrorDelta(reference,original,candidates[i]);
                float score=d[0]+d[1]+d[2];
                if (d[0]<=tolerance && d[1]<=tolerance && d[2]<=tolerance && score<best)
                {
                    best=score;
                    choice=i;
                }
            }
            return choice;
        }

        /// <summary>Eight outer widths across the upper 12% of an upright, single-view crop.
        /// Crop vertically from soles through crown, including clear horizontal margins.</summary>
        public static float[] CrownProfile(Color32[] pixels,int width,int height,RectInt crop)
        {
            if (pixels==null || width<=0 || height<=0 || (long)width*height!=pixels.Length ||
                crop.width<32 || crop.height<200 || crop.x<0 || crop.y<0 ||
                crop.x>width-crop.width || crop.y>height-crop.height)
                throw new ArgumentException("Expected an upright full-length crop.");
            var profile=new float[8];
            for (int i=0;i<profile.Length;i++)
            {
                int y=crop.height-1-Mathf.RoundToInt((i+.75f)*.015f*crop.height);
                var spans=new int[3];
                for (int j=0;j<3;j++)
                {
                    var row=new Scanline(pixels,width,crop,y+j-1);
                    int a=0,b=crop.width-1;
                    while (a<b && row.Contrast(a)<26) a++;
                    while (b>a && row.Contrast(b)<26) b--;
                    spans[j]=b-a;
                }
                Array.Sort(spans);
                if (spans[1]<2) throw new ArgumentException("Indistinct crown. Check crop, margins and contrast.");
                profile[i]=(spans[1]+1f)/crop.height;
            }
            return profile;
        }

        /// <summary>Compare matched front, side and back profiles. Negative means improved.
        /// Report each view separately to keep a front improvement from hiding a rear regression.</summary>
        public static float[] CrownErrorDelta(float[][] reference,float[][] before,float[][] after)
        {
            var delta=new float[3];
            foreach (var set in new[]{reference,before,after})
            {
                if (set==null || set.Length!=3) throw new ArgumentException("Expected three views.");
                foreach (var view in set)
                {
                    if (view==null || view.Length!=8) throw new ArgumentException("Expected eight samples.");
                    foreach (var v in view)
                        if (!float.IsFinite(v) || v<=0) throw new ArgumentException("Invalid profile.");
                }
            }
            for (int i=0;i<3;i++)
                for (int j=0;j<8;j++)
                    delta[i]+=(Math.Abs(reference[i][j]-after[i][j])-Math.Abs(reference[i][j]-before[i][j]))/8;
            return delta;
        }

        /// <summary>
        /// Use bottom-up GetPixels32 data and a single-view crop in the same pixel coordinates.
        /// Returns shoulder, chest, waist and hip widths divided by visible height, measured
        /// at 80%, 72%, 62% and 56% from the soles. Each band uses a median within ±0.8%.
        /// When sleeves overlap, retry the waist at 60% and interpolate an obscured chest.
        /// </summary>
        public static float[] Measure(Color32[] pixels, int width, int height, RectInt crop)
        {
            if (pixels == null || width <= 0 || height <= 0 || (long)width * height != pixels.Length)
                throw new ArgumentException("Supply the entire texture in bottom-up order.", nameof(pixels));
            if (crop.width < 32 || crop.height < 96 || crop.x < 0 || crop.y < 0 ||
                crop.x > width - crop.width || crop.y > height - crop.height)
                throw new ArgumentException("Use an in-bounds front crop at least 32 by 96 pixels.", nameof(crop));

            int w = crop.width;
            int first = crop.height, last = -1, consecutive = 0;
            for (int y = 0; y < crop.height; y++)
            {
                var row = new Scanline(pixels, width, crop, y);
                int signal = 0;
                for (int x = 0; x < w; x++)
                    if (row.Contrast(x) >= 26 && ++signal > .02f * crop.height) break;
                consecutive = signal > .02f * crop.height ? consecutive + 1 : 0;
                if (consecutive < 3) continue;
                first = Math.Min(first, y - 2);
                last = y;
            }
            int stature = last - first + 1;
            if (stature < 80 || stature < .65f * crop.height)
                throw new ArgumentException("Frame a full-length figure with sufficient contrast.", nameof(crop));

            int radius = Math.Max(1, (int)Math.Round(.008 * stature));
            int gap = Math.Max(1, (int)Math.Round(.0065 * stature));
            var values = new int[2 * radius + 1];
            float Band(double level)
            {
                int y = first + (int)Math.Round(level * (stature - 1));
                for (int i = 0; i < values.Length; i++)
                {
                    var row = new Scanline(pixels, width, crop, y + i - radius);
                    int left = row.Edge(-1, w, stature, gap), right = row.Edge(1, w, stature, gap);
                    values[i] = left < 0 || right < 0 ? 0 : right - left + 1;
                }
                Array.Sort(values);
                float ratio = (float)values[radius] / stature;
                if (ratio < .08f || ratio > .38f)
                    throw new ArgumentException("Center the figure and keep the arms clear of the torso.", nameof(crop));
                return ratio;
            }

            float shoulders = Band(.80), chest = Band(.72), waist = Band(.62), hips = Band(.56);
            if (waist > .9f * shoulders) waist = Math.Min(waist, Band(.60));
            if (chest > shoulders) chest = shoulders + (waist - shoulders) * (8f / 18f);
            return new[] { shoulders, chest, waist, hips };
        }

        // Predict the background separately per row. Premultiplication ignores hidden RGB
        // in transparent render targets, including transparent pixels with white RGB.
        readonly struct Scanline
        {
            readonly Color32[] pixels;
            readonly int start;
            readonly Color32 left, right;
            readonly float scale;

            public Scanline(Color32[] pixels, int width, RectInt crop, int y)
            {
                this.pixels = pixels;
                start = (crop.y + y) * width + crop.x;
                left = Premultiply(pixels[start + 1]);
                right = Premultiply(pixels[start + crop.width - 2]);
                scale = 1f / (crop.width - 3);
            }

            static Color32 Premultiply(Color32 p) => p.a == 255 ? p :
                new Color32((byte)(p.r * p.a / 255), (byte)(p.g * p.a / 255), (byte)(p.b * p.a / 255), p.a);

            public float Contrast(int x)
            {
                var p = Premultiply(pixels[start + x]);
                float t = (x - 1) * scale;
                float Diff(int v, int a, int b) => Math.Abs(v - (a + t * (b - a)));
                return Math.Max(Math.Max(Diff(p.r, left.r, right.r), Diff(p.g, left.g, right.g)),
                    Math.Max(Diff(p.b, left.b, right.b), Diff(p.a, left.a, right.a)));
            }

            public int Edge(int side, int width, int stature, int gap)
            {
                // Cross central gaps such as an open jacket or dark shirt. Stop at the
                // first sustained gap beyond the torso core to exclude a detached arm.
                int center = side < 0 ? (width - 1) / 2 : width / 2;
                int edge = -1;
                for (int i = 0; i < width / 2; i++)
                {
                    if (Contrast(center + side * i) >= 10) edge = i;
                    if (i >= .075 * stature && i - edge >= gap) break;
                }
                return edge < 0 ? -1 : center + side * edge;
            }
        }
    }
}
