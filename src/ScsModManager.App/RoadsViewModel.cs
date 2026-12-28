using System.Windows.Media.Imaging;
using ScsModManager.Core;

namespace ScsModManager.App;

/// <summary>Вкладка «Дороги»: те же замены картинок, но вместо модели план из всех участков.</summary>
public sealed class RoadsViewModel(MainViewModel main, ModLibrary library, Action<string> reveal) : TexturesViewModel(main, library, reveal)
{
    static readonly int[] Repeats = [1, 2, 4];
    static readonly string[] Climates = ["DEFAULT", "ALPINE", "DESERT", "SAVANNAH", "TROPICAL", "TUNDRA"];

    int _climate, _turn, _spread, _repeat = 1, _marks;
    (string Road, string Name, Picture Picture)? _one;
    (string Road, string Name)? _curb;
    BitmapSource? _plan;

    protected override string FirstModName => "SCSMM_Roads";
    protected override string Hint => L.T("Выберите дорогу слева");
    public override IReadOnlyList<string>? Sections => null;
    protected override bool Belongs(GameItem item) => item.Section == GameSection.Roads;

    /// <summary>План дороги сверху, собранный из её картинок.</summary>
    public BitmapSource? Plan { get => _plan; private set { _plan = value; Changed(); } }
    /// <summary>Климат карты: от него зависят просёлок и переход к нему.</summary>
    public int Climate { get => _climate; set { _climate = value; Changed(); _ = ShowSlotsAsync(); } }

    /// <summary>Можно ли сделать выбранную дорогу из одной картинки.</summary>
    public bool CanSpread => Selected?.Item is { } item && RoadSkin.Fits(item);
    public string SpreadText => !CanSpread ? L.T("Просёлку не подходит: трава нарисована на самих картинках дороги.")
        : string.Join("   ", new[]
        {
            _one is { } one && one.Road == Selected!.Item.Id ? L.F($"Дорога: «{one.Name}»") : null,
            _curb is { } curb && curb.Road == Selected!.Item.Id ? L.F($"Тротуар: «{curb.Name}»") : null,
        }.OfType<string>()) is { Length: > 0 } chosen ? chosen
        : L.T("Выберите картинку для дороги, для тротуара или для обоих, либо перетащите их на кнопки. Рельеф и блеск программа сделает сама.");
    public bool CanSpreadCurb => CanSpread && Selected!.Item.HasSidewalk;
    /// <summary>Размер рисунка: 0 - крупный, 1 - обычный, 2 - мелкий.</summary>
    public int Repeat { get => _repeat; set { _repeat = value; Changed(); _ = SpreadAsync(); } }
    /// <summary>0 - с разметкой обычного асфальта, 1 - без неё.</summary>
    public int Marks { get => _marks; set { _marks = value; Changed(); _ = SpreadAsync(); } }

    /// <summary>Делает все участки выбранной дороги из одной картинки. До сохранения это обычные несохранённые замены.</summary>
    public Task SpreadAsync(string file) => Guard(async () =>
    {
        if (!CanSpread) return;
        var road = Selected!.Item.Id;
        _one = (road, Path.GetFileName(file), await Task.Run(() => Picture.Load(file)));
        await SpreadAsync();
    });

    /// <summary>Тротуар выбранной дороги из одной картинки.</summary>
    public Task SpreadCurbAsync(string file) => Guard(async () =>
    {
        if (!CanSpreadCurb || Selected?.Item is not { } item || Catalog is not { } catalog) return;
        var made = await Task.Run(() => new RoadSkin(catalog).MakeCurb(item, Picture.Load(file)));
        _curb = (item.Id, Path.GetFileName(file));
        await PutAsync(made);
    });

    Task SpreadAsync() => Guard(async () =>
    {
        if (_one is not { } one || Selected?.Item is not { } item || item.Id != one.Road || Catalog is not { } catalog) return;
        int turn = ++_spread;
        var options = new RoadSkinOptions(Repeats[_repeat], _marks == 0);
        var made = await Task.Run(() => new RoadSkin(catalog).Make(item, one.Picture, options));
        if (turn == _spread) await PutAsync(made); // иначе за это время выбрали другое
    });

    protected override Task RevertAllAsync()
    {
        _spread++;
        _one = null;
        _curb = null;
        return base.RevertAllAsync();
    }

    protected override IEnumerable<(GameTexture Texture, string Title)> Shown(GameItem item) =>
        item.RoadIn(Climates[_climate]).SelectMany(p => p.Textures.Select(t => (t, $"{Title(p.Piece)}. {Title(t.Kind)}")))
            .DistinctBy(s => s.t.Path, StringComparer.OrdinalIgnoreCase);

    protected override async Task ShowPreviewAsync()
    {
        int turn = ++_turn;
        Changed(nameof(CanSpread));
        Changed(nameof(CanSpreadCurb));
        Changed(nameof(SpreadText));
        Changed(nameof(CanRevertAll));
        BitmapSource? plan = null;
        if (Selected?.Item is { } item && Catalog is { } catalog)
        {
            var find = Finder(catalog);
            var parts = item.RoadIn(Climates[_climate]).Where(p => p.Piece != RoadPiece.Curb || item.HasSidewalk).ToDictionary(p => p.Piece, p => p.Textures[0].Path);
            plan = await Task.Run(() => RoadPlan.Draw(piece => parts.TryGetValue(piece, out var path) ? find(path) : null).ToImage());
        }
        if (turn == _turn) Plan = plan;
    }

    static string Title(RoadPiece piece) => piece switch
    {
        RoadPiece.Straight => L.T("Прямая"),
        RoadPiece.TurnLane => L.T("Перед перекрёстком"),
        RoadPiece.Corner => L.T("Поворот"),
        RoadPiece.TCross => L.T("Т-образный перекрёсток"),
        RoadPiece.FourWay => L.T("Перекрёсток и тупик"),
        RoadPiece.Transition => L.T("Переход в просёлок"),
        RoadPiece.Curb => L.T("Край дороги"),
        _ => L.T("Стройка"),
    };
}

/// <summary>
/// Складывает участки в кусочек города, чтобы были видны стыки. Как картинки повёрнуты, понятно по их разметке:
/// прямая идёт сверху вниз, поворот соединяет верх и лево, у Т-образного закрыт верх, у перехода асфальт внизу.
/// Тротуар по 0.1 ширины взят из XML дорог. Повороты и тротуар сверены с игрой: полосы перед перекрёстком она ставит у крестового, верхом к нему.
/// </summary>
public static class RoadPlan
{
    [Flags]
    enum Side { None = 0, Top = 1, Right = 2, Bottom = 4, Left = 8, All = 15 }

    const int Columns = 6, Rows = 3;
    const double Curb = 0.1;

    // Поворот в четвертях по часовой стрелке
    static readonly (int X, int Y, RoadPiece Piece, int Turn)[] Cells =
    [
        (0, 0, RoadPiece.Corner, 2), (1, 0, RoadPiece.Straight, 1), (2, 0, RoadPiece.TCross, 0), (3, 0, RoadPiece.Straight, 1), (4, 0, RoadPiece.TCross, 0), (5, 0, RoadPiece.Transition, 1),
        (0, 1, RoadPiece.Straight, 0), (2, 1, RoadPiece.TurnLane, 2), (4, 1, RoadPiece.Straight, 0),
        (0, 2, RoadPiece.Corner, 1), (1, 2, RoadPiece.TurnLane, 1), (2, 2, RoadPiece.FourWay, 0), (3, 2, RoadPiece.TurnLane, 3), (4, 2, RoadPiece.Corner, 0),
    ];

    static Side Open(RoadPiece piece) => piece switch
    {
        RoadPiece.Corner => Side.Top | Side.Left,
        RoadPiece.TCross => Side.Left | Side.Right | Side.Bottom,
        RoadPiece.FourWay => Side.All,
        _ => Side.Top | Side.Bottom,
    };

    public static Picture Draw(Func<RoadPiece, Picture?> find, int tile = 256)
    {
        int width = Columns * tile, height = Rows * tile;
        var to = new byte[width * height * 4];
        for (int i = 0; i < to.Length; i += 4) (to[i], to[i + 1], to[i + 2], to[i + 3]) = (72, 104, 92, 255); // трава
        var tiles = Cells.Select(c => c.Piece).Distinct().Select(p => (p, find(p)?.Resize(tile, tile))).Where(p => p.Item2 != null).ToDictionary(p => p.p, p => p.Item2!);
        int strip = (int)Math.Round(tile * Curb);
        var curb = find(RoadPiece.Curb)?.Resize(strip, strip * 2);
        foreach (var cell in Cells)
        {
            var piece = tiles.ContainsKey(cell.Piece) ? cell.Piece : RoadPiece.Straight; // у просёлка нет перехода и полосы поворота
            if (!tiles.TryGetValue(piece, out var road)) continue;
            var open = Open(piece);
            for (int y = 0; y < tile; y++)
                for (int x = 0; x < tile; x++)
                {
                    // Точка картинки, которая после поворота попадает в (x, y)
                    var (u, v) = cell.Turn switch { 1 => (y, tile - 1 - x), 2 => (tile - 1 - x, tile - 1 - y), 3 => (tile - 1 - y, x), _ => (x, y) };
                    int at = ((cell.Y * tile + y) * width + cell.X * tile + x) * 4;
                    Put(to, at, road, (v * tile + u) * 4);
                    if (curb == null) continue;
                    var near = (u < strip ? Side.Left : 0) | (u >= tile - strip ? Side.Right : 0) | (v < strip ? Side.Top : 0) | (v >= tile - strip ? Side.Bottom : 0);
                    bool corner = (near & (Side.Left | Side.Right)) != 0 && (near & (Side.Top | Side.Bottom)) != 0;
                    if ((near & ~open) == 0 && !corner) continue;
                    bool along = (near & ~open & (Side.Left | Side.Right)) != 0 || (near & (Side.Top | Side.Bottom)) == 0;
                    var (across, length) = along ? (u < strip ? u : tile - 1 - u, v) : (v < strip ? v : tile - 1 - v, u);
                    Put(to, at, curb, (length % curb.Height * curb.Width + Math.Min(across, curb.Width - 1)) * 4);
                }
        }
        return new(width, height, to);
    }

    static void Put(byte[] to, int at, Picture from, int i)
    {
        int alpha = from.Pixels[i + 3];
        for (int c = 0; c < 3; c++) to[at + c] = (byte)((from.Pixels[i + c] * alpha + to[at + c] * (255 - alpha)) / 255);
    }
}
