using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace ValorantPorting.Features.Studio;

/// <summary>Reading ActorX meshes and assembling the parts of a model, off the UI thread.</summary>
public partial class StudioPage
{
    // Material slots of the assembled model are numbered per part.
    private const int SlotRange = 1000;

    /// <summary>A mesh as read from its ActorX file, in Unreal space, with its bones in model space.</summary>
    private sealed class Shape
    {
        public required Point3D[] Points;
        public required Point[] Uvs;
        public required int[] Triangles;
        public required Dictionary<int, int[]> Slots;
        public required Dictionary<string, Pose> Bones;
    }
    private readonly record struct Pose(Quaternion Rotation, Vector3D Offset)
    {
        public static readonly Pose Identity = new(Quaternion.Identity, new Vector3D());
        public Point3D Apply(Point3D point) => (Point3D)(Offset + Turn(Rotation, (Vector3D)point));
        // the child is expressed in this pose's space
        public Pose Then(Pose child) => new(Rotation * child.Rotation, Offset + Turn(Rotation, child.Offset));
        private static Vector3D Turn(Quaternion q, Vector3D v)
        {
            var u = new Vector3D(q.X, q.Y, q.Z);
            var t = 2 * Vector3D.CrossProduct(u, v);
            return v + q.W * t + Vector3D.CrossProduct(u, t);
        }
    }

    internal static MeshGeometry3D ReadMesh(string file) => Build([Read(file)], [Pose.Identity], new());

    private static Shape Read(string file)
    {
        var points = new List<Point3D>();
        var wedges = new List<Point3D>();
        var uvs = new List<Point>();
        var triangles = new List<int>();
        var slots = new Dictionary<int, List<int>>();
        var bones = new Dictionary<string, Pose>(StringComparer.OrdinalIgnoreCase);
        using var input = new BinaryReader(File.OpenRead(file));
        var stream = input.BaseStream;
        while (stream.Position < stream.Length)
        {
            var tag = Encoding.ASCII.GetString(input.ReadBytes(20)).TrimEnd('\0');
            input.ReadInt32();
            int stride = input.ReadInt32(), count = input.ReadInt32();
            long start = stream.Position, end = start + (long)stride * count;
            if (stride < 0 || count < 0 || end > stream.Length || count > 5000000) throw new InvalidDataException();
            var skeleton = tag.StartsWith("REFSKELT");
            if (tag is "PNTS0000" or "VTXW0000" or "FACE0000" or "FACE3200" || skeleton)
            {
                if (stride < (tag == "FACE0000" ? 7 : tag == "FACE3200" ? 13 : skeleton ? 120 : 12)) throw new InvalidDataException();
                var world = new Pose[skeleton ? count : 0];
                for (int i = 0; i < count; i++)
                {
                    stream.Position = start + (long)i * stride;
                    switch (tag)
                    {
                        // ActorX mirrors Y; undo it to work in Unreal space
                        case "PNTS0000":
                            var x = input.ReadSingle(); var y = input.ReadSingle(); var z = input.ReadSingle();
                            points.Add(new Point3D(x, -y, z)); break;
                        case "VTXW0000":
                            var point = input.ReadInt32();
                            if ((uint)point >= points.Count) throw new InvalidDataException();
                            wedges.Add(points[point]);
                            uvs.Add(new Point(input.ReadSingle(), input.ReadSingle())); break;
                        case "FACE0000" or "FACE3200":
                            for (int k = 0; k < 3; k++)
                            {
                                int n = tag == "FACE0000" ? input.ReadUInt16() : input.ReadInt32();
                                if ((uint)n >= wedges.Count) throw new InvalidDataException();
                                triangles.Add(n);
                            }
                            var slot = input.ReadByte();
                            if (!slots.TryGetValue(slot, out var bucket)) slots.Add(slot, bucket = new List<int>());
                            bucket.AddRange(triangles.GetRange(triangles.Count - 3, 3));
                            break;
                        default:
                            var name = Encoding.ASCII.GetString(input.ReadBytes(64)).TrimEnd('\0', ' ');
                            input.ReadInt32(); input.ReadInt32();
                            var parent = input.ReadInt32();
                            // the writer mirrors Y and stores the root rotation inverted
                            float qx = input.ReadSingle(), qy = -input.ReadSingle(), qz = input.ReadSingle(), qw = input.ReadSingle();
                            if (i == 0) qw = -qw;
                            float px = input.ReadSingle(), py = -input.ReadSingle(), pz = input.ReadSingle();
                            var local = new Pose(new Quaternion(qx, qy, qz, qw), new Vector3D(px, py, pz));
                            world[i] = i == 0 || (uint)parent >= i ? local : world[parent].Then(local);
                            bones.TryAdd(name, world[i]);
                            break;
                    }
                }
            }
            stream.Position = end;
        }
        if (triangles.Count == 0) throw new InvalidDataException(LocalizationManager.Get("ErrEmptyMesh"));
        return new Shape
        {
            Points = wedges.ToArray(), Uvs = uvs.ToArray(), Triangles = triangles.ToArray(),
            Slots = slots.ToDictionary(p => (int)p.Key, p => p.Value.ToArray()), Bones = bones
        };
    }

    // Where each part sits in the assembled model: an attachment follows the bone it hangs from.
    private static Pose[] Place(IReadOnlyList<Part> members, Shape[] shapes)
    {
        var poses = Enumerable.Repeat(Pose.Identity, members.Count).ToArray();
        var placed = new bool[members.Count];
        void Visit(int index)
        {
            placed[index] = true;
            foreach (var attachment in members[index].Source!.Attatchments)
            {
                var child = -1;
                for (var i = 0; i < members.Count && child < 0; i++)
                    if (!placed[i] && members[i].Source!.MeshName == attachment.AttatchmentName) child = i;
                if (child < 0) continue;
                if (attachment.BoneName != null && shapes[index].Bones.TryGetValue(attachment.BoneName, out var bone))
                    poses[child] = poses[index].Then(bone);
                Visit(child);
            }
        }
        var attached = members.SelectMany(m => m.Source!.Attatchments.Select(a => a.AttatchmentName)).ToHashSet();
        for (var i = 0; i < members.Count; i++)
            if (!placed[i] && !attached.Contains(members[i].Source!.MeshName)) Visit(i);
        return poses;
    }

    // One mesh for the solid and wire modes and one per material slot for the textured one,
    // fitted to two units around the origin.
    private static MeshGeometry3D Build(Shape[] shapes, Pose[] poses, Dictionary<int, MeshGeometry3D> sections)
    {
        var positions = new List<Point3D>();
        var uvs = new PointCollection();
        var indices = new Int32Collection();
        var buckets = new Dictionary<int, Int32Collection>();
        for (var i = 0; i < shapes.Length; i++)
        {
            var offset = positions.Count;
            // Unreal is Z up; the view is Y up
            foreach (var point in shapes[i].Points) { var p = poses[i].Apply(point); positions.Add(new Point3D(p.X, p.Z, p.Y)); }
            foreach (var uv in shapes[i].Uvs) uvs.Add(uv);
            foreach (var n in shapes[i].Triangles) indices.Add(offset + n);
            foreach (var slot in shapes[i].Slots)
            {
                var bucket = new Int32Collection(slot.Value.Length);
                foreach (var n in slot.Value) bucket.Add(offset + n);
                buckets[i * SlotRange + slot.Key] = bucket;
            }
        }
        double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
        foreach (var p in positions)
        {
            minX = Math.Min(minX, p.X); minY = Math.Min(minY, p.Y); minZ = Math.Min(minZ, p.Z);
            maxX = Math.Max(maxX, p.X); maxY = Math.Max(maxY, p.Y); maxZ = Math.Max(maxZ, p.Z);
        }
        var center = new Point3D((minX + maxX) / 2, (minY + maxY) / 2, (minZ + maxZ) / 2);
        var scale = 2 / Math.Max(.001, Math.Max(maxX - minX, Math.Max(maxY - minY, maxZ - minZ)));
        var points = new Point3DCollection(positions.Count);
        foreach (var p in positions) points.Add((Point3D)((p - center) * scale));
        points.Freeze(); uvs.Freeze(); indices.Freeze();
        var mesh = new MeshGeometry3D { Positions = points, TextureCoordinates = uvs, TriangleIndices = indices };
        mesh.Freeze();
        foreach (var item in buckets)
        {
            item.Value.Freeze();
            var section = new MeshGeometry3D { Positions = points, TextureCoordinates = uvs, TriangleIndices = item.Value };
            section.Freeze();
            sections.Add(item.Key, section);
        }
        return mesh;
    }
}
