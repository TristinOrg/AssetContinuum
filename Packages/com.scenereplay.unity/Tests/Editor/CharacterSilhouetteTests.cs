using System;
using NUnit.Framework;
using SceneReplay.Unity.Editor;
using UnityEngine;

namespace SceneReplay.Unity.Tests
{
    public sealed class CharacterSilhouetteTests
    {
        [Test]
        public void CrownReviewKeepsRearRegressionVisible()
        {
            float[] Sample(int span)
            {
                var pixels=new Color32[Width*Height];
                for (int y=0;y<Height;y++)
                    for (int x=30;x<30+span;x++) pixels[y*Width+x]=Color.white;
                return CharacterSilhouette.CrownProfile(pixels,Width,Height,Crop);
            }
            var a=Sample(20);
            var b=Sample(25);
            var d=CharacterSilhouette.CrownErrorDelta(new[]{a,a,a},new[]{b,a,a},new[]{a,a,b});
            Assert.AreEqual(-5f/220,d[0],.00001f);
            Assert.AreEqual(0,d[1]);
            Assert.AreEqual(-d[0],d[2]);
            Assert.Throws<ArgumentException>(()=>Sample(0));
            Assert.Throws<ArgumentException>(()=>CharacterSilhouette.CrownErrorDelta(null,null,null));
        }

        [Test]
        public void CrownSelectionCanKeepOriginalWhenFrontImprovesButSideRegresses()
        {
            float[] Row(float x)=>new[]{x,x,x,x,x,x,x,x};
            var goal=new[]{Row(.12f),Row(.12f),Row(.12f)};
            var start=new[]{Row(.14f),Row(.12f),Row(.12f)};
            var risk=new[]{Row(.12f),Row(.121f),Row(.12f)};
            Assert.AreEqual(-1,CharacterSilhouette.ChooseCrown(goal,start,new[]{risk,start}));
            Assert.AreEqual(0,CharacterSilhouette.ChooseCrown(goal,start,new[]{risk},.002f));
            Assert.AreEqual(1,CharacterSilhouette.ChooseCrown(goal,start,new[]{risk,goal,goal}));
            Assert.Throws<ArgumentException>(()=>CharacterSilhouette.ChooseCrown(goal,start,new[]{risk},float.NaN));
        }

        const int Width = 104, Height = 224;
        static readonly RectInt Crop = new RectInt(4, 2, 96, 220);

        static Color32[] Figure(bool transparent, int chest = 42, int shoulders = 48)
        {
            var data = new Color32[Width * Height];
            for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
            {
                int row = y - 12;
                int span = row >= 170 ? 20 : row >= 152 ? shoulders :
                    row >= 135 ? chest : row >= 118 ? 34 : row >= 100 ? 38 : 30;
                int distance = Math.Abs(x * 2 + 1 - Width);
                bool arm = row >= 96 && row < 150 && distance >= 68 && distance < 78;
                bool coat = row >= 0 && row < 200 && distance < span;
                byte grey = (byte)(60 + x + y / 4);
                var background = new Color32(grey, grey, grey, (byte)(transparent ? 0 : 255));
                data[y * Width + x] = arm || coat || row == 207 || x == 1
                    ? new Color32(20, 15, 10, 255) : background;
            }
            return data;
        }

        [TestCase(true)]
        [TestCase(false)]
        public void MeasuresOnlyTheSelectedBodyAndIgnoresSingleRowNoise(bool transparent)
        {
            var data = Figure(transparent);
            var original = (Color32[])data.Clone();
            var ratios = CharacterSilhouette.Measure(data, Width, Height, Crop);
            CollectionAssert.AreEqual(new[] { .24f, .21f, .17f, .19f }, ratios);
            CollectionAssert.AreEqual(original, data);
        }

        [Test]
        public void OverlappingSleevesDoNotTurnChestIntoArmSpan()
        {
            var ratios = CharacterSilhouette.Measure(Figure(false, chest: 62), Width, Height, Crop);
            Assert.AreEqual(.24f + (.17f - .24f) * 8 / 18, ratios[1], 1e-6f);
        }

        [Test]
        public void RejectsOutstretchedArmsAndMissingSignal()
        {
            Assert.Throws<ArgumentException>(() => CharacterSilhouette.Measure(
                Figure(false, shoulders: 84), Width, Height, Crop));
            Assert.Throws<ArgumentException>(() => CharacterSilhouette.Measure(
                new Color32[Width * Height], Width, Height, Crop));
        }

        [Test]
        public void RejectsMismatchedDimensionsAndCropsOutsideTheTexture()
        {
            var data = Figure(false);
            Assert.Throws<ArgumentException>(() => CharacterSilhouette.Measure(null, Width, Height, Crop));
            Assert.Throws<ArgumentException>(() => CharacterSilhouette.Measure(data, Width + 1, Height, Crop));
            Assert.Throws<ArgumentException>(() => CharacterSilhouette.Measure(data, Width, Height,
                new RectInt(5, 20, 96, 220)));
            Assert.Throws<ArgumentException>(() => CharacterSilhouette.Measure(data, Width, Height,
                new RectInt(int.MaxValue, 2, 96, 220)));
        }
    }
}
