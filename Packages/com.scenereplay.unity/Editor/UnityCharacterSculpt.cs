using System.Linq;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    public static partial class UnityCharacterBuilder
    {
        private sealed partial class Character
        {
            CharacterPhysique physique;
            float headScale = 1;
            Vector3 HeadPoint(Vector3 p) => (Vector3.up*1760 + (p-Vector3.up*1760)*headScale)*.001f;

            internal void Customize(CharacterDesign design, bool sport)
            {
                physique = design.body;
                headScale = 1 + .12f*design.headScale;
                Tailor(sport);
                int Pigment(Layer layer)
                {
                    Color32 c = palette[layer].gamma;
                    return (c.r << 16) | (c.g << 8) | c.b;
                }
                var face = Get(Layer.Face);
                CharacterPortrait Expression(float blink=0,float smile=0,float open=0) =>
                    new(design.face,Pigment(Layer.Face),sport ? 0x905232 : 0x505d70,Pigment(Layer.Hair),blink,smile,open);
                var rest = Expression();
                for (int i=0;i<rest.Points.Count;i++)
                {
                    var p = rest.Points[i];
                    Vertex(face,Zone.Head,HeadPoint(p),p.x/180+.5f,(p.y-1500)/240);
                    int c = rest.Colors[i];
                    face.Colors.Add(new Color32((byte)(c>>16),(byte)(c>>8),(byte)c,255));
                }
                face.Triangles.AddRange(rest.Indices);
                void Morph(string name,CharacterPortrait pose)
                {
                    for (int i=0;i<pose.Points.Count;i++)
                        if (!rest.Points[i].Equals(pose.Points[i]))
                            Animate(face,name,i,HeadPoint(pose.Points[i]));
                }
                Morph("Blink",Expression(blink:1));
                Morph("Smile",Expression(smile:1));
                Morph("JawOpen",Expression(open:1));

                var hair = new CharacterHair(sport,design.fringe,design.hairVolume,palette[Layer.Hair].gamma);
                var locks = Get(Layer.Hair);
                float top = hair.Points.Max(p=>p.y);
                foreach (var p in hair.Points)
                {
                    var point = p;
                    point.y += Mathf.InverseLerp(1700,top,p.y)*(1760-top);
                    Vertex(locks,Zone.Head,HeadPoint(point),p.x/250+.5f,(p.y-1500)/260);
                }
                locks.Colors.AddRange(hair.Colors);
                locks.Triangles.AddRange(hair.Indices);
            }
        }
    }
}
