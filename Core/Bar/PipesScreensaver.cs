using System.Diagnostics;
using HyprNetShell.Rendering;
using HyprNetShell.Rendering.Primitives;

namespace HyprNetShell.Core.Bar;

public sealed class PipesScreensaver
{
    private enum LineStyle
    {
        Single,
        Double,
        Rounded,
        Knobby,
    }

    private readonly record struct Direction(int X, int Y);
    private readonly record struct Tile(Direction Incoming, Direction Outgoing, Color Color, LineStyle Style);

    private sealed class Pipe(int x, int y, Direction direction, Color color, LineStyle style)
    {
        public int X { get; set; } = x;
        public int Y { get; set; } = y;
        public Direction Direction { get; set; } = direction;
        public int Remaining { get; set; } = Random.Shared.Next(3, 17);
        public Color Color { get; } = color;
        public LineStyle Style { get; } = style;
    }

    private const double STEP_SECONDS = 1.0 / 14;
    private const int STEPS_PER_ROUND = 420;

    private static readonly Color[] Palette =
    [
        Color.FromRgb(255, 96, 116), Color.FromRgb(94, 157, 255),
        Color.FromRgb(92, 224, 135), Color.FromRgb(255, 202, 81),
        Color.FromRgb(204, 129, 255), Color.FromRgb(64, 218, 222),
    ];

    private readonly Dictionary<(int X, int Y), Tile> _tiles = [];
    private readonly List<Pipe> _pipes = [];
    private long _lastFrame;
    private double _elapsed;
    private int _steps;
    private int _columns;
    private int _rows;
    private int _size;

    public void Draw(IRenderApi renderer)
    {
        var now = Stopwatch.GetTimestamp();
        var size = 2 * Math.Max(5, (int)MathF.Round(Math.Min(renderer.Width, renderer.Height) / 128f));
        var columns = (renderer.Width + size - 1) / size;
        var rows = (renderer.Height + size - 1) / size;
        if (columns == 0 || rows == 0)
        {
            return;
        }

        if (_size != size || _columns != columns || _rows != rows)
        {
            _size = size;
            _columns = columns;
            _rows = rows;
            Restart();
            _elapsed = STEP_SECONDS;
        }
        else
        {
            _elapsed += Math.Min(.25, Stopwatch.GetElapsedTime(_lastFrame, now).TotalSeconds);
        }

        _lastFrame = now;
        while (_elapsed >= STEP_SECONDS)
        {
            if (_steps == STEPS_PER_ROUND)
            {
                Restart();
            }

            Advance();
            _elapsed -= STEP_SECONDS;
        }

        renderer.FillRect(new Rect(0, 0, renderer.Width, renderer.Height), Color.Black);
        foreach (var (position, tile) in _tiles)
        {
            DrawTile(renderer, position.X * _size, position.Y * _size, tile);
        }
    }

    private void Restart()
    {
        _tiles.Clear();
        _pipes.Clear();
        _steps = 0;
        var random = Random.Shared;
        var styles = Enum.GetValues<LineStyle>();
        var choices = new LineStyle[Palette.Length];
        for (var i = 0; i < choices.Length; i++)
        {
            choices[i] = i < styles.Length ? styles[i] : styles[random.Next(styles.Length)];
        }

        random.Shuffle(choices);
        for (var i = 0; i < Palette.Length; i++)
        {
            var sign = random.Next(2) == 0 ? 1 : -1;
            var direction = random.Next(2) == 0 ? new Direction(sign, 0) : new Direction(0, sign);
            _pipes.Add(new Pipe(random.Next(_columns), random.Next(_rows), direction, Palette[i], choices[i]));
        }
    }

    private void Advance()
    {
        foreach (var pipe in _pipes)
        {
            var incoming = pipe.Direction;
            if (--pipe.Remaining == 0)
            {
                var sign = Random.Shared.Next(2) == 0 ? 1 : -1;
                pipe.Direction = new Direction(incoming.Y * sign, incoming.X * sign);
                pipe.Remaining = Random.Shared.Next(3, 17);
            }

            // Replacing a whole character cell leaves a gap in the older line at crossings.
            _tiles[(pipe.X, pipe.Y)] = new Tile(incoming, pipe.Direction, pipe.Color, pipe.Style);
            pipe.X = (pipe.X + pipe.Direction.X + _columns) % _columns;
            pipe.Y = (pipe.Y + pipe.Direction.Y + _rows) % _rows;
        }

        _steps++;
    }

    private void DrawTile(IRenderApi renderer, int left, int top, Tile tile)
    {
        var half = _size / 2f;
        var x = left + half;
        var y = top + half;
        var width = Math.Max(2, MathF.Round(_size / 8f));
        var dx = tile.Outgoing.X - tile.Incoming.X;
        var dy = tile.Outgoing.Y - tile.Incoming.Y;
        var straight = tile.Incoming == tile.Outgoing;
        if (!straight && tile.Style == LineStyle.Rounded)
        {
            Span<Point> arc = stackalloc Point[9];
            for (var i = 0; i < arc.Length; i++)
            {
                var angle = MathF.PI * .5f * i / (arc.Length - 1);
                arc[i] = new Point(x + dx * half * (1 - MathF.Cos(angle)),
                    y + dy * half * (1 - MathF.Sin(angle)));
            }

            renderer.StrokePath(arc, width, tile.Color, 1, Color.Transparent, 0, default);
            return;
        }

        if (tile.Style == LineStyle.Double)
        {
            DrawStroke(-width);
            DrawStroke(width);
            return;
        }

        DrawStroke(0);
        if (tile.Style == LineStyle.Knobby)
        {
            var radius = width * 1.5f;
            renderer.FillRoundedRect(new Rect(x - radius, y - radius, radius * 2, radius * 2), radius, tile.Color);
        }

        void DrawStroke(float offset)
        {
            var r = width / 2;
            if (straight)
            {
                renderer.FillRect(tile.Outgoing.X != 0
                    ? new Rect(left, y + offset - r, _size, width)
                    : new Rect(x + offset - r, top, width, _size), tile.Color);
                return;
            }

            // Offset both legs toward the inside of the bend, keeping the two rails separate.
            var bendX = x + dx * offset;
            var bendY = y + dy * offset;
            var length = half - offset + r;
            renderer.FillRect(new Rect(dx > 0 ? bendX - r : left, bendY - r, length, width), tile.Color);
            renderer.FillRect(new Rect(bendX - r, dy > 0 ? bendY - r : top, width, length), tile.Color);
        }
    }
}
