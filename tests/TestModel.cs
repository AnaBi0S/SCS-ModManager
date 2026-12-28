using System.Text;

/// <summary>Маленькая модель .xac, собранная вручную: куб со стороной 2, поднятый узлом на 1. Файлов EA здесь нет.</summary>
static class TestModel
{
    public static byte[] Cube(params (string Role, string File)[] textures)
    {
        var all = new MemoryStream();
        var w = new BinaryWriter(all);
        w.Write("XAC "u8);
        w.Write([1, 0, 0, 1]);

        Chunk(0, 3, b =>
        {
            Floats(b, 0, 0, 0, 1, 0, 0, 0, 1, 0, 1, 0, 1, 1, 1, 0, 0, 0);
            b.Write(-1);
            b.Write(-1);
        });
        Chunk(3, 1, b => { b.Write(new byte[84]); Text(b, "Default"); });
        Chunk(5, 1, b =>
        {
            foreach (int n in new[] { 2, 0, 1, textures.Length }) b.Write(n);
            Text(b, "Cube");
            Text(b, "Blinn.fx");
            b.Write(0); Text(b, "AlphaTest");
            b.Write(0); Text(b, "AlphaBlend");
            Floats(b, 1, 1, 1, 1); Text(b, "lightColor");
            foreach (var (role, file) in textures) { Text(b, role); Text(b, file); }
        });

        float[][] sides = [[0, 0, 1], [0, 0, -1], [1, 0, 0], [-1, 0, 0], [0, 1, 0], [0, -1, 0]];
        var positions = new List<float>();
        var normals = new List<float>();
        var uv = new List<float>();
        var indices = new List<int>();
        foreach (var n in sides)
        {
            float[] a = n[1] != 0 ? [1, 0, 0] : [0, 1, 0], c = [n[1] * a[2] - n[2] * a[1], n[2] * a[0] - n[0] * a[2], n[0] * a[1] - n[1] * a[0]];
            int first = positions.Count / 3;
            foreach (var (s, t) in new[] { (-1, -1), (1, -1), (1, 1), (-1, 1) })
            {
                for (int i = 0; i < 3; i++) positions.Add(n[i] + s * a[i] + t * c[i]);
                normals.AddRange(n);
                uv.AddRange([(s + 1) / 2f, (t + 1) / 2f]);
            }
            indices.AddRange(new[] { 0, 1, 2, 0, 2, 3 }.Select(i => first + i));
        }
        Chunk(1, 1, b =>
        {
            foreach (int n in new[] { 0, 8, 24, 36, 1, 4 }) b.Write(n);
            b.Write(new byte[4]);
            Layer(b, 0, 12, positions);
            Layer(b, 1, 12, normals);
            Layer(b, 3, 8, uv);
            Layer(b, 3, 8, uv);
            foreach (int n in new[] { 36, 24, 1, 0 }) b.Write(n);
            foreach (int i in indices) b.Write(i);
        });
        return all.ToArray();

        void Chunk(int id, int version, Action<BinaryWriter> body)
        {
            var part = new MemoryStream();
            body(new BinaryWriter(part));
            w.Write(id);
            w.Write((int)part.Length);
            w.Write(version);
            w.Write(part.ToArray());
        }
    }

    static void Layer(BinaryWriter b, int type, int size, List<float> values)
    {
        b.Write(type);
        b.Write(size);
        b.Write(0);
        Floats(b, [.. values]);
    }

    static void Floats(BinaryWriter b, params float[] values) { foreach (float v in values) b.Write(v); }

    static void Text(BinaryWriter b, string text)
    {
        b.Write(text.Length);
        b.Write(Encoding.ASCII.GetBytes(text));
    }
}
