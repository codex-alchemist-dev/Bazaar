using System.Globalization;

namespace Bazaar.Client.Icons.Tests;

/// <summary>
/// A strict reader for SVG path data (SVG 1.1 section 8.3 grammar) that walks every command and samples the outline, so a test can check
/// that path data parses and where it lies without a UI toolkit. Throws <see cref="FormatException"/> on anything malformed.
/// </summary>
internal static class SvgPathReader
{
    public readonly record struct Bounds(double Left, double Top, double Right, double Bottom);

    public readonly record struct Result(Bounds Bounds, int Subpaths, int Commands);

    private const int _curveSamples = 48;

    public static Result Read(string data)
    {
        var tokens = Tokenize(data);
        if (tokens.Count == 0 || tokens[0] is not ('M' or 'm'))
        {
            throw new FormatException("Path data must start with a move command.");
        }

        var minX = double.PositiveInfinity;
        var minY = double.PositiveInfinity;
        var maxX = double.NegativeInfinity;
        var maxY = double.NegativeInfinity;
        void Add(double x, double y)
        {
            if (!double.IsFinite(x) || !double.IsFinite(y))
            {
                throw new FormatException("Path point is not finite.");
            }

            minX = Math.Min(minX, x);
            minY = Math.Min(minY, y);
            maxX = Math.Max(maxX, x);
            maxY = Math.Max(maxY, y);
        }

        double cx = 0, cy = 0, startX = 0, startY = 0, lastCtrlX = 0, lastCtrlY = 0;
        var lastCommand = ' ';
        var subpaths = 0;
        var commands = 0;
        var i = 0;
        while (i < tokens.Count)
        {
            if (tokens[i] is not char command)
            {
                throw new FormatException($"Expected a command at token {i}.");
            }

            i++;
            commands++;
            var relative = char.IsLower(command);
            var upper = char.ToUpperInvariant(command);
            if (upper == 'Z')
            {
                cx = startX;
                cy = startY;
                lastCommand = 'Z';
                continue;
            }

            var first = true;
            do
            {
                double ox = relative ? cx : 0, oy = relative ? cy : 0;
                switch (upper)
                {
                    case 'M':
                        if (first)
                        {
                            cx = ox + Number(tokens, ref i);
                            cy = oy + Number(tokens, ref i);
                            startX = cx;
                            startY = cy;
                            subpaths++;
                            Add(cx, cy);
                        }
                        else
                        {
                            cx = ox + Number(tokens, ref i);
                            cy = oy + Number(tokens, ref i);
                            Add(cx, cy);
                        }

                        break;
                    case 'L':
                        cx = ox + Number(tokens, ref i);
                        cy = oy + Number(tokens, ref i);
                        Add(cx, cy);
                        break;
                    case 'H':
                        cx = ox + Number(tokens, ref i);
                        Add(cx, cy);
                        break;
                    case 'V':
                        cy = oy + Number(tokens, ref i);
                        Add(cx, cy);
                        break;
                    case 'C' or 'S':
                        {
                            double x1, y1;
                            if (upper == 'C')
                            {
                                x1 = ox + Number(tokens, ref i);
                                y1 = oy + Number(tokens, ref i);
                            }
                            else
                            {
                                (x1, y1) = lastCommand is 'C' or 'S' ? ((2 * cx) - lastCtrlX, (2 * cy) - lastCtrlY) : (cx, cy);
                            }

                            var x2 = ox + Number(tokens, ref i);
                            var y2 = oy + Number(tokens, ref i);
                            var x = ox + Number(tokens, ref i);
                            var y = oy + Number(tokens, ref i);
                            for (var s = 1; s <= _curveSamples; s++)
                            {
                                var t = s / (double)_curveSamples;
                                var u = 1 - t;
                                Add(
                                    (u * u * u * cx) + (3 * u * u * t * x1) + (3 * u * t * t * x2) + (t * t * t * x),
                                    (u * u * u * cy) + (3 * u * u * t * y1) + (3 * u * t * t * y2) + (t * t * t * y));
                            }

                            (lastCtrlX, lastCtrlY, cx, cy) = (x2, y2, x, y);
                            break;
                        }

                    case 'Q' or 'T':
                        {
                            double x1, y1;
                            if (upper == 'Q')
                            {
                                x1 = ox + Number(tokens, ref i);
                                y1 = oy + Number(tokens, ref i);
                            }
                            else
                            {
                                (x1, y1) = lastCommand is 'Q' or 'T' ? ((2 * cx) - lastCtrlX, (2 * cy) - lastCtrlY) : (cx, cy);
                            }

                            var x = ox + Number(tokens, ref i);
                            var y = oy + Number(tokens, ref i);
                            for (var s = 1; s <= _curveSamples; s++)
                            {
                                var t = s / (double)_curveSamples;
                                var u = 1 - t;
                                Add((u * u * cx) + (2 * u * t * x1) + (t * t * x), (u * u * cy) + (2 * u * t * y1) + (t * t * y));
                            }

                            (lastCtrlX, lastCtrlY, cx, cy) = (x1, y1, x, y);
                            break;
                        }

                    case 'A':
                        {
                            var rx = Math.Abs(Number(tokens, ref i));
                            var ry = Math.Abs(Number(tokens, ref i));
                            var phi = Number(tokens, ref i);
                            var large = Flag(tokens, ref i);
                            var sweep = Flag(tokens, ref i);
                            var x = ox + Number(tokens, ref i);
                            var y = oy + Number(tokens, ref i);
                            SampleArc(cx, cy, rx, ry, phi, large, sweep, x, y, Add);
                            (cx, cy) = (x, y);
                            break;
                        }

                    default:
                        throw new FormatException($"Unknown path command '{command}'.");
                }

                lastCommand = upper == 'M' ? 'L' : upper;
                first = false;
            }
            while (i < tokens.Count && tokens[i] is double);
        }

        return new Result(new Bounds(minX, minY, maxX, maxY), subpaths, commands);
    }

    // SVG 1.1 appendix F.6.5: endpoint to centre parameterisation, with radii scaled up when they cannot span the chord.
    private static void SampleArc(
        double x1, double y1, double rx, double ry, double phiDegrees, bool large, bool sweep, double x2, double y2, Action<double, double> add)
    {
        if (rx == 0 || ry == 0 || (x1 == x2 && y1 == y2))
        {
            add(x2, y2);
            return;
        }

        var phi = phiDegrees * Math.PI / 180;
        var cos = Math.Cos(phi);
        var sin = Math.Sin(phi);
        var dx = (x1 - x2) / 2;
        var dy = (y1 - y2) / 2;
        var x1p = (cos * dx) + (sin * dy);
        var y1p = (-sin * dx) + (cos * dy);
        var lambda = (x1p * x1p / (rx * rx)) + (y1p * y1p / (ry * ry));
        if (lambda > 1)
        {
            rx *= Math.Sqrt(lambda);
            ry *= Math.Sqrt(lambda);
        }

        var num = (rx * rx * ry * ry) - (rx * rx * y1p * y1p) - (ry * ry * x1p * x1p);
        var den = (rx * rx * y1p * y1p) + (ry * ry * x1p * x1p);
        var coef = Math.Sqrt(Math.Max(0, num / den)) * (large == sweep ? -1 : 1);
        var cxp = coef * rx * y1p / ry;
        var cyp = -coef * ry * x1p / rx;
        var centreX = (cos * cxp) - (sin * cyp) + ((x1 + x2) / 2);
        var centreY = (sin * cxp) + (cos * cyp) + ((y1 + y2) / 2);
        var theta1 = Math.Atan2((y1p - cyp) / ry, (x1p - cxp) / rx);
        var theta2 = Math.Atan2((-y1p - cyp) / ry, (-x1p - cxp) / rx);
        var delta = theta2 - theta1;
        if (sweep && delta < 0)
        {
            delta += 2 * Math.PI;
        }
        else if (!sweep && delta > 0)
        {
            delta -= 2 * Math.PI;
        }

        for (var s = 1; s <= _curveSamples; s++)
        {
            var t = theta1 + (delta * s / _curveSamples);
            var ex = rx * Math.Cos(t);
            var ey = ry * Math.Sin(t);
            add((cos * ex) - (sin * ey) + centreX, (sin * ex) + (cos * ey) + centreY);
        }
    }

    private static double Number(List<object> tokens, ref int i)
    {
        if (i >= tokens.Count || tokens[i] is not double value)
        {
            throw new FormatException($"Expected a number at token {i}.");
        }

        i++;
        return value;
    }

    private static bool Flag(List<object> tokens, ref int i)
    {
        var value = Number(tokens, ref i);
        return value switch
        {
            0 => false,
            1 => true,
            _ => throw new FormatException($"Arc flag at token {i - 1} must be 0 or 1."),
        };
    }

    private static List<object> Tokenize(string data)
    {
        var tokens = new List<object>();
        var i = 0;
        while (i < data.Length)
        {
            var c = data[i];
            if (c is ' ' or ',' or '\t' or '\n' or '\r')
            {
                i++;
            }
            else if ("MmLlHhVvCcSsQqTtAaZz".Contains(c, StringComparison.Ordinal))
            {
                tokens.Add(c);
                i++;
            }
            else if (c is '-' or '+' or '.' || char.IsAsciiDigit(c))
            {
                var start = i;
                if (c is '-' or '+')
                {
                    i++;
                }

                var digits = 0;
                while (i < data.Length && char.IsAsciiDigit(data[i]))
                {
                    i++;
                    digits++;
                }

                if (i < data.Length && data[i] == '.')
                {
                    i++;
                    while (i < data.Length && char.IsAsciiDigit(data[i]))
                    {
                        i++;
                        digits++;
                    }
                }

                if (digits == 0)
                {
                    throw new FormatException($"Malformed number at {start}.");
                }

                if (i < data.Length && data[i] is 'e' or 'E')
                {
                    i++;
                    if (i < data.Length && data[i] is '-' or '+')
                    {
                        i++;
                    }

                    var exponent = 0;
                    while (i < data.Length && char.IsAsciiDigit(data[i]))
                    {
                        i++;
                        exponent++;
                    }

                    if (exponent == 0)
                    {
                        throw new FormatException($"Malformed exponent at {start}.");
                    }
                }

                tokens.Add(double.Parse(data.AsSpan(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture));
            }
            else
            {
                throw new FormatException($"Unexpected character '{c}' at {i}.");
            }
        }

        return tokens;
    }
}
