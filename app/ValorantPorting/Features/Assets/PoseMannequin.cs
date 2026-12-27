using System;
using System.Collections.Generic;
using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using ValorantPorting.Services;

namespace ValorantPorting.Features.Assets;

// Each shell is constructed in the skeleton's reference space. Its bind transform
// compensates for bone roll, so the same mesh can follow different agent skeletons.
internal sealed class PoseMannequin
{
    private readonly record struct Part(int Bone, Matrix4x4 Bind, MatrixTransform3D Transform);
    private readonly List<Part> _parts = new();
    private readonly Dictionary<string,int> _index = new(StringComparer.OrdinalIgnoreCase);
    private readonly Matrix4x4[] _rest;
    private readonly float _scale;
    public Model3DGroup Model { get; } = new();
    public bool Available => _parts.Count >= 5;

    private static Material Finish(byte r, byte g, byte b)
    {
        var material = new MaterialGroup();
        material.Children.Add(new DiffuseMaterial(new SolidColorBrush(Color.FromRgb(r,g,b))));
        material.Children.Add(new SpecularMaterial(new SolidColorBrush(Color.FromRgb(55,59,65)),28));
        material.Freeze();
        return material;
    }
    private static readonly Material Ivory = Finish(247,248,252);
    private static readonly Material Joint = Finish(158,171,190);

    // Cross sections from bottom to top: height, depth, width, forward offset.
    private readonly record struct Ring(double Height,double Depth,double Width,double Offset=0);
    private static MeshGeometry3D Shell(params Ring[] rings)
    {
        const int sides=24;
        var mesh=new MeshGeometry3D();
        for(int i=0;i<rings.Length;i++)
        {
            var ring=rings[i];
            for(int j=0;j<sides;j++)
            {
                var angle=Math.Tau*j/sides;
                mesh.Positions.Add(new Point3D(ring.Offset+ring.Depth*Math.Cos(angle),ring.Width*Math.Sin(angle),ring.Height));
                if(i==0) continue;
                int a=(i-1)*sides+j, b=(i-1)*sides+(j+1)%sides;
                mesh.TriangleIndices.Add(a); mesh.TriangleIndices.Add(b); mesh.TriangleIndices.Add(a+sides);
                mesh.TriangleIndices.Add(b); mesh.TriangleIndices.Add(b+sides); mesh.TriangleIndices.Add(a+sides);
            }
        }
        mesh.Freeze();
        return mesh;
    }
    private static MeshGeometry3D Round()
    {
        var rings=new Ring[15];
        for(int i=0;i<rings.Length;i++)
        {
            var angle=Math.PI*(i/14d-.5);
            rings[i]=new(Math.Sin(angle),Math.Cos(angle),Math.Cos(angle));
        }
        return Shell(rings);
    }

    private static readonly MeshGeometry3D Ball=Round();
    private static readonly MeshGeometry3D Skull=Shell(
        new(-.108,0,0,.082),new(-.096,.043,.052,.066),new(-.062,.082,.086,.039),
        new(-.012,.113,.101,.018),new(.049,.123,.109,.008),new(.106,.111,.099,.002),
        new(.15,.072,.073),new(.166,.038,.042),new(.171,0,0));
    private static readonly MeshGeometry3D Chest=Shell(
        new(-.10,0,0),new(-.06,.093,.121),new(.07,.12,.155),new(.39,.145,.197,.014),
        new(.64,.145,.205,.016),new(.80,.119,.18,.009),new(.96,.078,.099),new(1,0,0));
    private static readonly MeshGeometry3D Waist=Shell(
        new(-.1,0,0),new(.02,.102,.132),new(.45,.104,.126),new(.85,.11,.134),new(1.08,0,0));
    private static readonly MeshGeometry3D Hips=Shell(
        new(-.155,0,0),new(-.135,.076,.113,-.018),new(-.069,.133,.175,-.018),
        new(.008,.127,.17,-.012),new(.085,.104,.14),new(.095,0,0));
    private static readonly MeshGeometry3D Upper=Shell(
        new(.01,0,0),new(.065,.79,.79),new(.26,1,1),new(.48,.94,.94),
        new(.84,.66,.66),new(.94,.6,.6),new(.97,0,0));
    private static readonly MeshGeometry3D Lower=Shell(
        new(.025,0,0),new(.08,.83,.83),new(.27,1,1),new(.47,.88,.88),
        new(.82,.54,.54),new(.96,.49,.49),new(.99,0,0));
    private static readonly MeshGeometry3D Shoe=Shell(
        new(-.122,0,0,.061),new(-.118,.145,.059,.064),new(-.101,.159,.069,.067),
        new(-.062,.152,.067,.065),new(-.026,.094,.058,.018),new(.012,.056,.049),new(.03,0,0));
    private static readonly MeshGeometry3D Palm=Shell(
        new(-.16,0,0),new(.04,.034,.043),new(.43,.036,.058),new(.86,.028,.059),new(1.15,0,0));

    public PoseMannequin(MotionClip clip)
    {
        _rest=new Matrix4x4[clip.Names.Length];
        clip.Pose(-1,_rest);
        for(int i=0;i<clip.Names.Length;i++) _index.TryAdd(clip.Names[i],i);
        _scale=Distance("Head","Pelvis") is >.3f and <1.2f ?
            Math.Clamp(Distance("Head","Pelvis")/.69f,.72f,1.32f) : 1f;
        var x=Vector3.UnitX;
        var y=Vector3.UnitY;
        var z=Vector3.UnitZ;
        Fixed("Pelvis",Hips,Vector3.Zero,Vector3.One);
        Span("Spine1","Spine3",Waist,1,1,y);
        Span("Spine3","Neck",Chest,1,1,y);
        Span("Neck","Head",Upper,.062f,.061f,y);
        Fixed("Head",Skull,Vector3.Zero,Vector3.One);
        // A subtle nose and ear forms make the facing direction visible in profile.
        Fixed("Head",Ball,new(.128f,0,.007f),new(.023f,.016f,.028f));
        foreach(var side in new[]{"L_","R_"})
        {
            Fixed("Head",Ball,new(-.005f,side=="L_"?.103f:-.103f,.01f),new(.021f,.013f,.034f));
            Span(side+"Clavicle",side+"Shoulder",Upper,.068f,.068f,z);
            Socket(side+"Shoulder",.082f,Ivory);
            Span(side+"Shoulder",side+"Elbow",Upper,.067f,.063f,x);
            Socket(side+"Elbow",.047f,Joint);
            Span(side+"Elbow",side+"Hand",Lower,.059f,.055f,x);
            Socket(side+"Hand",.033f,Joint);
            Span(side+"Hip",side+"Knee",Upper,.103f,.093f,y);
            Socket(side+"Hip",.078f,Joint);
            Socket(side+"Knee",.061f,Joint);
            Span(side+"Knee",side+"Foot",Lower,.079f,.068f,y);
            Socket(side+"Foot",.045f,Joint);
            Fixed(side+"Foot",Shoe,Vector3.Zero,Vector3.One);

            var across=Point(side+"Index1")-Point(side+"Pinky1");
            if(!Span(side+"Hand",side+"Middle1",Palm,1,1,across))
                Fixed(side+"Hand",Ball,Vector3.Zero,new(.055f,.045f,.071f));
            foreach(var finger in new[]{"Index","Middle","Ring","Pinky","Thumb"})
            {
                var name=side+finger;
                float r=finger=="Thumb"?.017f:finger=="Pinky"?.011f:.014f;
                for(int j=1;j<=3;j++)
                {
                    var end=j==3 ? Point(name+"3")+(Point(name+"3")-Point(name+"2"))*.75f : Point(name+(j+1));
                    if(Has(name+j) && Has(name+(j==3 ? 2 : j+1)))
                        Segment(name+j,end,Ball,r,r,y,true);
                }
            }
        }
    }
    private bool Has(string name) => _index.ContainsKey(name);
    private Vector3 Point(string name) => _index.TryGetValue(name,out var i)?_rest[i].Translation:Vector3.Zero;
    private float Distance(string a,string b) => Has(a)&&Has(b) ? Vector3.Distance(Point(a),Point(b)) : 0;
    private void Socket(string bone,float radius,Material finish) =>
        Fixed(bone,Ball,Vector3.Zero,new Vector3(radius),finish);
    private void Fixed(string bone, MeshGeometry3D shape, Vector3 offset, Vector3 size, Material? finish=null)
    {
        if(!Has(bone)) return;
        Add(bone,shape,Matrix4x4.CreateScale(size*_scale)*Matrix4x4.CreateTranslation(Point(bone)+offset*_scale),finish??Ivory);
    }
    private bool Span(string bone,string end,MeshGeometry3D shape,float depth,float width,Vector3 axis) =>
        Has(bone) && Has(end) && Segment(bone,Point(end),shape,depth,width,axis,false);

    private bool Segment(string bone,Vector3 end,MeshGeometry3D shape,float depth,float width,Vector3 axis,bool rounded)
    {
        var a=Point(bone);
        var z=end-a;
        if(z.LengthSquared()<.000001f || z.LengthSquared()>1.5f) return false;
        var dir=Vector3.Normalize(z);
        var x=Vector3.Cross(axis,dir);
        if(x.LengthSquared()<.000001f) x=Vector3.Cross(Math.Abs(dir.Z)>.9f?Vector3.UnitX:Vector3.UnitZ,dir);
        x=Vector3.Normalize(x);
        var y=Vector3.Cross(dir,x)*width*_scale;
        x*=depth*_scale;
        if(rounded) { a+=z*.5f; z=z*.5f+dir*depth*_scale*.85f; }
        Add(bone,shape,new Matrix4x4(x.X,x.Y,x.Z,0,y.X,y.Y,y.Z,0,z.X,z.Y,z.Z,0,a.X,a.Y,a.Z,1),Ivory);
        return true;
    }
    private void Add(string name,MeshGeometry3D shape,Matrix4x4 reference,Material finish)
    {
        int bone=_index[name];
        if(!Matrix4x4.Invert(_rest[bone],out var inverse)) return;
        var transform=new MatrixTransform3D();
        Model.Children.Add(new GeometryModel3D(shape,finish){Transform=transform});
        _parts.Add(new(bone,reference*inverse,transform));
    }

    public void Update(Matrix4x4[] world)
    {
        foreach(var part in _parts)
        {
            var m=part.Bind*world[part.Bone];
            part.Transform.Matrix=new Matrix3D(m.M11,m.M12,m.M13,0,m.M21,m.M22,m.M23,0,
                m.M31,m.M32,m.M33,0,m.M41,m.M42,m.M43,1);
        }
    }
}
