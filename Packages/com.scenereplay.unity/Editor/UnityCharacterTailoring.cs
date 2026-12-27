using System.Linq;
using UnityEngine;

namespace SceneReplay.Unity.Editor
{
    public static partial class UnityCharacterBuilder
    {
        /// <summary>Fit the two tailored garments to ratios returned by CharacterSilhouette.
        /// For the high track hem the lowest band is measured at the hem itself.</summary>
        public static CharacterDesign FitOutfit(CharacterDesign source, string preset, float build,
            float[] widths, out float before, out float after)
        {
            if (preset is not ("uniform" or "track") || !(build>=.75f && build<=1.4f))
                throw new System.ArgumentException("Expected a tailored preset and valid build.");
            bool sport = preset=="track";
            var result = source.FitBody(widths,b=>Character.Widths(sport,b,build),out before,out after);
            // Arms can inflate chest measurements. Keep the tailored drape as a prior.
            var src = source.body;
            var dst = result.body;
            dst.chestWidth = Mathf.Lerp(src.chestWidth,dst.chestWidth,.35f);
            dst.shoulderWidth = Mathf.Lerp(src.shoulderWidth,dst.shoulderWidth,.45f);
            dst.waistWidth = Mathf.Lerp(src.waistWidth,dst.waistWidth,.48f);
            dst.hipWidth = Mathf.Lerp(src.hipWidth,dst.hipWidth,.48f);
            var actual = Character.Widths(sport,dst,build);
            after = Mathf.Sqrt(actual.Zip(widths,(a,b)=>(a-b)*(a-b)).Average());
            if (after < before) return result;
            after = before;
            return source.With("{}");
        }

        private sealed partial class Character
        {
            // All panel and trim samples use the same bind-space coordinates. The common
            // Vertex path applies the physique once, so trim follows the garment's folds.
            internal void Tailor(bool sport)
            {
                Loft(Layer.Skin,Zone.Neck,32,Y(1.406f,.070f,.056f),Y(1.456f,.053f,.053f),
                    Y(1.506f,.041f,.045f,0,-.005f),Y(1.57f,.042f,.05f,0,-.006f));
                Loft(Layer.Trousers,Zone.Body,32,Y(.832f,.133f,.086f,0,-.011f),
                    Y(.876f,.161f,.099f,0,-.009f),Y(.925f,.16f,.102f),Y(.98f,.147f,.092f));

                var shell = CoatProfile(sport);
                float hem = shell[0].Center.y;
                var shirt = new Ring[shell.Length+1];
                shirt[0] = Y(hem-.024f,.161f,.11f);
                for (int i=0;i<shell.Length;i++)
                {
                    var r = shell[i];
                    shirt[i+1] = new Ring(r.Center,r.A*.94f,r.B*.93f);
                }
                Loft(Layer.Lining,Zone.Body,48,shirt);

                // The standing collar opens further towards the chin on the track top.
                var collar = sport
                    ? new[] {Y(1.438f,.084f,.080f),Y(1.47f,.086f,.084f),Y(1.519f,.094f,.089f),Y(1.525f,.097f,.091f)}
                    : new[] {Y(1.451f,.081f,.077f),Y(1.47f,.071f,.072f),Y(1.505f,.064f,.065f),Y(1.509f,.065f,.065f)};
                if (!sport)
                    Loft(Layer.Lining,Zone.Neck,32,Y(1.447f,.066f,.068f),Y(1.514f,.059f,.061f));
                OpenCoat(shell,sport,false);
                OpenCoat(collar,sport,true);

                // Follow the front of the shell rather than bridging over its curvature.
                Vector3 Front(int row,float x)
                {
                    var r = shell[row];
                    float u = x/r.A.x;
                    return new Vector3(x,r.Center.y,r.B.z*Mathf.Sqrt(1-u*u)+.002f);
                }
                if (!sport)
                {
                    foreach (int row in new[] { 4,6,8,10,11 })
                    {
                        var c = Front(row,.026f);
                        Oval(Layer.Straps,Zone.Body,c,new Vector3(.010f,.010f,.004f),12);
                        Oval(Layer.Metal,Zone.Body,c+Vector3.forward*.003f,new Vector3(.008f,.008f,.004f),12);
                    }
                    // A five-petal badge above the breast welt.
                    const float badgeX = -.092f;
                    for (int i=0;i<5;i++)
                    {
                        float a = i*2*Mathf.PI/5;
                        var p = Front(8,badgeX+.008f*Mathf.Sin(a))+Vector3.up*(.008f*Mathf.Cos(a));
                        Oval(Layer.Metal,Zone.Body,p,new Vector3(.0045f,.0045f,.0024f));
                    }
                    Bar(Layer.Straps,Zone.Body,Front(8,-.12f)-Vector3.up*.027f,
                        Front(8,-.064f)-Vector3.up*.027f,.003f);
                }

                foreach (int side in new[] {-1,1})
                {
                    if (sport)
                    {
                        Bar(Layer.Straps,Zone.Body,Front(4,side*.115f),Front(5,side*.135f),.003f);
                        Bar(Layer.Trim,Zone.Body,new Vector3(side*.079f,1.463f,0),
                            new Vector3(side*.157f,1.451f,0),.009f);
                    }
                    else
                    {
                        Oval(Layer.Metal,Zone.Neck,new Vector3(side*.035f,1.476f,.062f),
                            new Vector3(.004f,.005f,.003f));
                        for (int j=0;j<6;j++)
                            Bar(Layer.Straps,Zone.Body,Front(4,side*(.078f+.01f*j)),
                                Front(4,side*(.088f+.01f*j)),.004f);
                    }
                    TailoredArm(side,sport);
                    TailoredLeg(side,sport);
                }
            }

            static Ring[] CoatProfile(bool sport)
            {
                float hem = sport ? .990f : .934f;
                return new[]
                {
                    Y(hem,.169f,.116f), Y(hem+.008f,.171f,.117f),
                    Y(hem+.036f,.17f,.116f), Y(hem+.046f,sport ? .181f : .169f,sport ? .124f : .115f),
                    Y(1.091f,sport ? .172f : .159f,.113f), Y(1.146f,.158f,.108f),
                    Y(1.215f,.164f,.117f), Y(1.267f,.173f,.124f),
                    Y(1.33f,.185f,.128f), Y(1.375f,.196f,.118f),
                    Y(1.408f,.204f,.107f), Y(1.441f,.177f,.09f),
                    Y(1.466f,.097f,.074f), Y(1.469f,.064f,.062f)
                };
            }

            // Sample the outer garment itself. Arm pixels cannot be used in a T pose.
            internal static float[] Widths(bool sport, CharacterPhysique body, float build)
            {
                var rings = CoatProfile(sport);
                float Section(float y)
                {
                    float Edge(Ring r)
                    {
                        var q = body.Shape((r.Center+r.A)*1000);
                        float x = q.x - (sport?15:21)*Mathf.SmoothStep(0,1,Mathf.InverseLerp(90,190,q.x))*
                            Mathf.InverseLerp(1290,1400,q.y);
                        return x + Mathf.Min(x,210)*(build-1)*.78f;
                    }
                    int j=1;
                    while (j<rings.Length-1 && rings[j].Center.y<y) j++;
                    var a = rings[j-1];
                    var b = rings[j];
                    float x = Mathf.Lerp(Edge(a),Edge(b),Mathf.InverseLerp(a.Center.y,b.Center.y,y));
                    return 2*x/1760;
                }
                return new[] { Section(1.408f), Section(1.2672f), Section(1.0912f), Section(.9856f) };
            }

            void OpenCoat(Ring[] rings,bool sport,bool collar)
            {
                var zone = collar ? Zone.Neck : Zone.Body;
                var fabric = Get(Layer.Jacket);
                const int steps = 64;
                var edge = new Vector3[rings.Length];
                for (int i=0;i<rings.Length;i++)
                {
                    var r = rings[i];
                    float gap = sport ? .054f : .01f;
                    if (collar) gap += (sport ? .021f : .004f)*i/(rings.Length-1);
                    else gap += (sport ? .021f : .037f)*Mathf.Pow(Mathf.InverseLerp(1.09f,.92f,r.Center.y),2);
                    float start = Mathf.Asin(gap/r.A.x);
                    for (int j=0;j<=steps;j++)
                    {
                        float u = j/(float)steps;
                        float a = Mathf.Lerp(start,2*Mathf.PI-start,u);
                        Vector3 p = r.Center + r.A*Mathf.Sin(a)+r.B*Mathf.Cos(a);
                        if (sport && !collar && i>1 && i<6)
                            p.z += .004f*Mathf.Sin(a*8+i)*Mathf.Sin(u*Mathf.PI);
                        if (j==0) edge[i]=p;
                        int k = Vertex(fabric,zone,p,u,i/(rings.Length-1f));
                        if (i==0 || j==0) continue;
                        Tri(fabric,k-steps-2,k-steps-1,k);
                        Tri(fabric,k-steps-2,k,k-1);
                    }
                }
                foreach (int side in new[] {-1,1})
                {
                    Vector3 Edge(int row) => Vector3.Scale(edge[row],new Vector3(side,1,1));
                    for (int i=1;i<edge.Length;i++)
                        Bar(sport ? Layer.Metal : Layer.Straps,zone,Edge(i-1),Edge(i),sport ? .0025f : .0016f);
                    if (sport && !collar)
                        Bar(Layer.Metal,zone,Edge(1)+Vector3.forward*.003f,Edge(2)+Vector3.forward*.003f,.004f);
                }
            }

            void TailoredArm(int side,bool sport)
            {
                const float y = 1.406f;
                Ring A(float x,float h,float d,float z=0) => Arm(side,x,y,z,h,d);
                Ring[] sleeve = sport ? new[]
                {
                    A(.127f,.042f,.066f), A(.154f,.05f,.082f), A(.178f,.055f,.088f),
                    A(.195f,.055f,.089f), A(.215f,.054f,.087f),
                    A(.265f,.056f,.072f), A(.36f,.055f,.065f,-.006f),
                    A(.41f,.061f,.065f,-.009f), A(.436f,.051f,.055f,-.012f),
                    A(.459f,.059f,.066f,-.012f), A(.484f,.049f,.054f,-.012f),
                    A(.503f,.058f,.061f,-.011f), A(.524f,.044f,.05f,-.009f)
                } : new[]
                {
                    A(.127f,.04f,.066f), A(.154f,.049f,.082f), A(.178f,.052f,.084f),
                    A(.192f,.052f,.083f), A(.213f,.05f,.08f),
                    A(.282f,.051f,.064f), A(.39f,.052f,.059f,-.006f),
                    A(.465f,.05f,.056f,-.011f), A(.493f,.048f,.054f,-.012f),
                    A(.515f,.051f,.056f,-.011f), A(.548f,.048f,.053f,-.008f),
                    A(.632f,.045f,.049f,-.004f), A(.693f,.044f,.049f)
                };
                Loft(Layer.Jacket,Zone.Arm,32,sleeve);
                if (sport)
                {
                    // The stripe sits on the outside of the arm after lowering the rig.
                    var stripe = Get(Layer.Trim);
                    for (int j=0;j<sleeve.Length;j++)
                    {
                        var ring = sleeve[j];
                        for (int i=0;i<=4;i++)
                        {
                            float angle = -side*Mathf.PI*.5f+(i-2)*.102f;
                            var p = ring.Center+1.023f*(Mathf.Sin(angle)*ring.A+Mathf.Cos(angle)*ring.B);
                            int k=Vertex(stripe,Zone.Arm,p,i*.25f,j/(sleeve.Length-1f));
                            if (i==0 || j==0) continue;
                            Tri(stripe,k-6,k-5,k);
                            Tri(stripe,k-6,k,k-1);
                        }
                    }
                    Loft(Layer.Trim,Zone.Arm,24,A(.518f,.05f,.056f,-.009f),A(.528f,.047f,.052f,-.009f),
                        A(.558f,.044f,.047f,-.007f));
                    Loft(Layer.Skin,Zone.Arm,24,A(.546f,.041f,.044f,-.007f),A(.584f,.04f,.041f,-.006f),
                        A(.643f,.033f,.036f,-.003f),A(.713f,.025f,.03f));
                    if (side>0)
                        Loft(Layer.Trim,Zone.Arm,24,A(.668f,.034f,.037f),A(.677f,.036f,.039f),
                            A(.71f,.032f,.036f),A(.718f,.031f,.035f));
                }
                else
                {
                    Loft(Layer.Lining,Zone.Arm,24,A(.683f,.041f,.046f),A(.706f,.038f,.042f));
                    for (int i=0;i<3;i++)
                        Oval(Layer.Metal,Zone.Arm,new Vector3(side*(.678f-.016f*i),y,-.051f),
                            new Vector3(.005f,.005f,.003f));
                }

                // A relaxed hand with individually tapered fingers and a separated thumb.
                Loft(Layer.Skin,Zone.Arm,20,A(.69f,.027f,.031f),A(.726f,.024f,.032f),
                    A(.753f,.024f,.041f),A(.793f,.019f,.042f),A(.807f,.015f,.038f));
                float[] lengths = {.059f,.074f,.082f,.076f};
                for (int i=0;i<4;i++)
                {
                    float z=(i-1.5f)*.02f, tip=.8f+lengths[i], radius=.0084f+i*.00035f;
                    Loft(Layer.Skin,Zone.Arm,10,Arm(side,.794f,y,z,.013f,.01f),
                        Arm(side,tip-.04f,y-.002f,z*1.08f,radius*1.2f,radius),
                        Arm(side,tip-.019f,y-.007f,z*1.12f,radius,radius*.94f),
                        Arm(side,tip-.005f,y-.014f,z*1.13f,radius*.86f,radius*.8f),
                        Arm(side,tip,y-.016f,z*1.13f,.004f,.004f));
                }
                Bar(Layer.Skin,Zone.Arm,new Vector3(side*.741f,y-.005f,.022f),
                    new Vector3(side*.769f,y-.021f,.051f),.016f,.013f);
                Bar(Layer.Skin,Zone.Arm,new Vector3(side*.765f,y-.02f,.048f),
                    new Vector3(side*.801f,y-.026f,.064f),.014f,.008f);
            }

            void TailoredLeg(int side,bool sport)
            {
                Ring L(float y,float w,float d,float z=0,float x=.102f) => Y(y,w,d,side*x,z);
                float slack = sport ? .005f : 0;
                Loft(Layer.Trousers,Zone.Leg,32,
                    L(.102f,.061f,.069f),L(.122f,.06f,.073f),
                    L(.142f,.064f,.077f,.008f),L(.157f,.06f,.072f),
                    L(.179f,.065f,.077f,-.003f),L(.218f,.06f,.071f,-.004f),
                    L(.312f,.063f+slack,.075f,-.006f),L(.408f,.064f+slack,.074f,.002f),
                    L(.47f,.063f,.074f,.012f),L(.501f,.069f,.078f,.019f),
                    L(.54f,.071f+slack,.081f,.014f),L(.628f,.077f+slack,.088f,.01f,.098f),
                    L(.71f,.081f+slack,.095f,.004f,.092f),L(.793f,.088f,.103f,0,.088f),
                    L(.868f,.089f,.105f,-.006f,.081f),L(.915f,.08f,.094f,-.01f,.078f));
                Loft(Layer.Sole,Zone.Leg,32,L(0,.06f,.127f,.053f),L(.006f,.064f,.133f,.055f),
                    L(.028f,.065f,.135f,.055f),L(.036f,.063f,.133f,.055f));
                Loft(Layer.Boots,Zone.Leg,32,L(.032f,.063f,.133f,.055f),L(.046f,.062f,.131f,.054f),
                    L(.062f,.059f,.12f,.045f),L(.077f,.057f,.094f,.025f),
                    L(.104f,.055f,.073f,.008f),L(.139f,.056f,.067f));
                // Setback lace rows follow the sloped instep.
                for (int i=0;i<5;i++)
                {
                    float y=.077f+i*.007f, z=.125f-i*.0098f;
                    var center = new Vector3(side*.102f,y,z);
                    var rise = new Vector3(.03f,.002f,.001f);
                    Bar(Layer.Sole,Zone.Leg,center-rise,center+rise,.0027f);
                }
            }
        }
    }
}
