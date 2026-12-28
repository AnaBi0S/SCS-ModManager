using System.Numerics;
using System.Text;

namespace ScsModManager.Core;

/// <param name="Uv2">Вторая развёртка, если она есть.</param>
/// <param name="Material">Номер в списке материалов модели.</param>
public sealed record XacPart(Vector3[] Positions, Vector3[] Normals, Vector2[] Uv, Vector2[]? Uv2, int[] Indices, int Material);

/// <param name="Effect">Файл шейдера или пустая строка у простых материалов.</param>
/// <param name="Textures">Имена картинок без папки и расширения. Роль берётся из шейдера, у простых материалов из имени.</param>
public sealed record XacMaterial(string Name, string Effect, IReadOnlyDictionary<TextureKind, string> Textures, bool AlphaTest, bool AlphaBlend);

/// <summary>
/// Модель .xac (EMotion FX). Заголовок "XAC " и 4 байта, дальше куски: вид int32, размер int32, версия int32, данные.
/// Разбор выведен по файлам самой игры, кости и анимация не читаются.
/// </summary>
public sealed record XacModel(IReadOnlyList<XacPart> Parts, IReadOnlyList<XacMaterial> Materials)
{
    sealed class Node
    {
        public Matrix4x4 Local;
        public int Parent;
    }

    public static XacModel Parse(byte[] data)
    {
        if (data.Length < 8 || !data.AsSpan(0, 4).SequenceEqual("XAC "u8)) throw new ModException(L.T("Это не модель .xac"));
        if (data[6] != 0) throw new ModException(L.T("Модель записана в непривычном порядке байтов"));
        var nodes = new List<Node>();
        var materials = new List<XacMaterial>();
        var meshes = new List<(int Node, XacPart Part)>();
        try
        {
            for (int at = 8; at + 12 <= data.Length;)
            {
                int id = BitConverter.ToInt32(data, at), size = BitConverter.ToInt32(data, at + 4), version = BitConverter.ToInt32(data, at + 8);
                at += 12;
                // Объявленный размер иногда на несколько байтов врёт, поэтому каждый кусок читается до конца файла
                if (size < 0) throw new InvalidDataException();
                var r = new BinaryReader(new MemoryStream(data, at, data.Length - at));
                switch (id)
                {
                    case 0: nodes.Add(ReadNode(r, version)); break;
                    case 11: ReadNodes(r, nodes); break;
                    case 1: ReadMesh(r, meshes); break;
                    case 3: materials.Add(ReadPlainMaterial(r)); break;
                    case 4: ReadLayer(r, materials); break;
                    case 5: materials.Add(ReadEffect(r)); break;
                }
                at += size;
                if (at > data.Length) break;
            }
        }
        catch (Exception e) when (e is EndOfStreamException or InvalidDataException or ArgumentException or OverflowException or IndexOutOfRangeException)
        {
            throw new ModException(L.T("Модель повреждена или устроена иначе"), e);
        }
        var parts = meshes.Select(m => Placed(m.Part, World(nodes, m.Node))).ToList();
        return new(parts, materials);
    }

    static Vector3 V3(BinaryReader r) => new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
    static Quaternion Q(BinaryReader r) => new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());

    static string Str(BinaryReader r)
    {
        int length = r.ReadInt32();
        if (length is < 0 or > 4096) throw new InvalidDataException();
        return Encoding.Latin1.GetString(r.ReadBytes(length));
    }

    static Matrix4x4 Transform(BinaryReader r)
    {
        var turn = Q(r);
        Q(r); // поворот оси масштаба
        var move = V3(r);
        var scale = V3(r);
        V3(r);
        return Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(turn.LengthSquared() > 0 ? Quaternion.Normalize(turn) : Quaternion.Identity) * Matrix4x4.CreateTranslation(move);
    }

    static Node ReadNode(BinaryReader r, int version)
    {
        var local = Transform(r);
        r.ReadInt32();
        return new() { Local = local, Parent = r.ReadInt32() };
    }

    static void ReadNodes(BinaryReader r, List<Node> nodes)
    {
        int count = r.ReadInt32();
        r.ReadInt32();
        for (int i = 0; i < count; i++)
        {
            var local = Transform(r);
            r.ReadInt32();
            r.ReadInt32();
            int parent = r.ReadInt32();
            r.ReadBytes(8 + 64 + 4);
            Str(r);
            nodes.Add(new() { Local = local, Parent = parent });
        }
    }

    static void ReadMesh(BinaryReader r, List<(int, XacPart)> meshes)
    {
        int node = r.ReadInt32();
        r.ReadInt32();
        int vertices = r.ReadInt32(), indices = r.ReadInt32(), parts = r.ReadInt32(), layers = r.ReadInt32();
        bool collision = r.ReadByte() != 0;
        r.ReadBytes(3);
        if (vertices is < 0 or > 5_000_000 || indices is < 0 or > 20_000_000 || parts is < 0 or > 10_000 || layers is < 0 or > 64) throw new InvalidDataException();
        Vector3[]? positions = null, normals = null;
        var uvs = new List<Vector2[]>();
        for (int l = 0; l < layers; l++)
        {
            int type = r.ReadInt32(), size = r.ReadInt32();
            r.ReadInt32();
            var bytes = r.ReadBytes(checked(size * vertices));
            if (bytes.Length != size * vertices) throw new EndOfStreamException();
            if (type == 0 && size == 12) positions = To<Vector3>(bytes);
            else if (type == 1 && size == 12) normals = To<Vector3>(bytes);
            else if (type == 3 && size == 8) uvs.Add(To<Vector2>(bytes));
        }
        if (positions == null) throw new InvalidDataException();
        int first = 0;
        for (int p = 0; p < parts; p++)
        {
            int n = r.ReadInt32(), own = r.ReadInt32(), material = r.ReadInt32(), bones = r.ReadInt32();
            if (n < 0 || own < 0 || first + own > vertices || bones < 0) throw new InvalidDataException();
            var index = To<int>(r.ReadBytes(checked(n * 4)));
            if (index.Length != n || index.Any(i => i < 0 || i >= own)) throw new InvalidDataException();
            r.ReadBytes(checked(bones * 4));
            T[]? Part<T>(T[]? all) => all?.AsSpan(first, own).ToArray();
            if (!collision && n > 0)
                meshes.Add((node, new(Part(positions)!, Part(normals) ?? new Vector3[own], uvs.Count > 0 ? Part(uvs[0])! : new Vector2[own],
                    uvs.Count > 1 ? Part(uvs[1]) : null, index, material)));
            first += own;
        }
    }

    static T[] To<T>(byte[] bytes) where T : struct => System.Runtime.InteropServices.MemoryMarshal.Cast<byte, T>(bytes).ToArray();

    static XacMaterial ReadPlainMaterial(BinaryReader r)
    {
        r.ReadBytes(16 * 4 + 4 * 4 + 4); // четыре цвета, четыре числа, признаки
        return new(Str(r), "", new Dictionary<TextureKind, string>(), false, false);
    }

    static void ReadLayer(BinaryReader r, List<XacMaterial> materials)
    {
        r.ReadBytes(6 * 4);
        int material = r.ReadInt16();
        r.ReadBytes(2);
        var name = Clean(Str(r));
        if (material >= 0 && material < materials.Count && name != "")
            ((Dictionary<TextureKind, string>)materials[material].Textures).TryAdd(TextureCatalog.KindOf(name), name);
    }

    static XacMaterial ReadEffect(BinaryReader r)
    {
        int ints = r.ReadInt32(), floats = r.ReadInt32(), colors = r.ReadInt32(), pictures = r.ReadInt32();
        if (new[] { ints, floats, colors, pictures }.Any(n => n is < 0 or > 200)) throw new InvalidDataException();
        string name = Str(r), effect = Str(r);
        var numbers = new Dictionary<string, int>();
        for (int i = 0; i < ints; i++) { int v = r.ReadInt32(); numbers[Str(r)] = v; }
        for (int i = 0; i < floats; i++) { r.ReadSingle(); Str(r); }
        for (int i = 0; i < colors; i++) { Q(r); Str(r); }
        var textures = new Dictionary<TextureKind, string>();
        for (int i = 0; i < pictures; i++)
        {
            string role = Str(r), file = Clean(Str(r));
            TextureKind? kind = role switch
            {
                "diffuseTexture" => TextureKind.Color,
                "ambientTexture" => TextureKind.Ambient,
                "specularTexture" => TextureKind.Specular,
                "normalTexture" => TextureKind.Bump,
                "emissiveTexture" => TextureKind.Emissive,
                _ => null,
            };
            if (kind is { } k && file != "") textures[k] = file;
        }
        return new(name, effect, textures, numbers.GetValueOrDefault("AlphaTest") != 0, numbers.GetValueOrDefault("AlphaBlend") != 0);
    }

    static string Clean(string file)
    {
        file = file[(file.LastIndexOfAny(['\\', '/']) + 1)..];
        return file.LastIndexOf('.') is > 0 and var dot ? file[..dot] : file;
    }

    static Matrix4x4 World(List<Node> nodes, int node)
    {
        var world = Matrix4x4.Identity;
        for (int depth = 0; node >= 0 && node < nodes.Count && depth < 200; depth++, node = nodes[node].Parent) world *= nodes[node].Local;
        return world;
    }

    static XacPart Placed(XacPart p, Matrix4x4 m)
    {
        if (m.IsIdentity) return p;
        Matrix4x4.Invert(m, out var back);
        var forNormals = Matrix4x4.Transpose(back);
        return p with
        {
            Positions = [.. p.Positions.Select(v => Vector3.Transform(v, m))],
            Normals = [.. p.Normals.Select(v => { var n = Vector3.TransformNormal(v, forNormals); return n.LengthSquared() > 0 ? Vector3.Normalize(n) : n; })],
        };
    }
}
