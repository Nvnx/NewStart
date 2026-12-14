using System.Globalization;
using System.Text.RegularExpressions;

namespace NewStart.Services
{
    /// <summary>
    /// Answers a search that is a sum ("12*3+4", "sqrt(2)") or a conversion ("5 ft in cm",
    /// "70 f to c"), so the answer is the first result and Enter copies it.
    /// </summary>
    public static class QuickAnswer
    {
        /// <summary>What to show and what to copy, or null when the text is neither.</summary>
        public static (string Shown, string Value)? For(string text)
        {
            text = text.Trim();

            // Nobody types a sum this long, and the parser recurses once per bracket, sign and
            // power: a pasted wall of "(((((" would overflow the stack, which no catch can stop and
            // which takes the whole process — and with it the Start menu — down.
            if (text.Length == 0 || text.Length > MaxLength) return null;

            if (Convert(text) is { } converted) return converted;

            // A bare number is not a question.
            if (!Regex.IsMatch(text, @"[+\-*/^%()×÷]|sqrt|sin|cos|tan|log|ln|pi", RegexOptions.IgnoreCase)) return null;
            if (Regex.IsMatch(text, @"^[\d.,\s]+$")) return null;

            try
            {
                var parser = new Parser(text);
                double value = parser.Parse();
                if (double.IsNaN(value) || double.IsInfinity(value)) return null;

                string shown = Format(value);
                return ($"{text} = {shown}", shown);
            }
            catch
            {
                return null;
            }
        }

        private const int MaxLength = 256;

        private static string Format(double value) =>
            Math.Abs(value) >= 1e15 || (value != 0 && Math.Abs(value) < 1e-6)
                ? value.ToString("G10", CultureInfo.CurrentCulture)
                : Math.Round(value, 10).ToString("#,0.##########", CultureInfo.CurrentCulture);

        // ── Sums ─────────────────────────────────────────────────────────────

        /// <summary>Recursive descent over + - * / % ^, brackets, and a handful of functions.</summary>
        private sealed class Parser
        {
            private readonly string _s;
            private int _i;

            public Parser(string text) =>
                _s = text.Replace('×', '*').Replace('÷', '/').Replace(" ", string.Empty).ToLowerInvariant();

            public double Parse()
            {
                double value = Sum();
                if (_i != _s.Length) throw new FormatException();
                return value;
            }

            private double Sum()
            {
                double value = Product();
                while (_i < _s.Length && (_s[_i] == '+' || _s[_i] == '-'))
                    value = _s[_i++] == '+' ? value + Product() : value - Product();
                return value;
            }

            private double Product()
            {
                double value = Unary();
                while (_i < _s.Length && (_s[_i] is '*' or '/' or '%' or 'x'))
                {
                    char op = _s[_i++];
                    double right = Unary();
                    value = op switch { '/' => value / right, '%' => value % right, _ => value * right };
                }
                return value;
            }

            private double Power()
            {
                double value = Atom();
                if (_i < _s.Length && _s[_i] == '^')
                {
                    _i++;
                    // Right to left (2^3^2 is 2^9), and the exponent may carry a sign (2^-1).
                    value = Math.Pow(value, Unary());
                }
                return value;
            }

            private double Unary()
            {
                // Above the power, so -2^2 is -(2^2) = -4, as it is written on paper.
                if (_i < _s.Length && _s[_i] == '-') { _i++; return -Unary(); }
                if (_i < _s.Length && _s[_i] == '+') { _i++; return Unary(); }
                return Power();
            }

            // Belt to MaxLength's braces: a recursion bound that holds whatever the input length.
            private const int MaxDepth = 64;
            private int _depth;

            private double Atom()
            {
                if (_i >= _s.Length || ++_depth > MaxDepth) throw new FormatException();
                try { return AtomCore(); }
                finally { _depth--; }
            }

            private double AtomCore()
            {

                if (_s[_i] == '(')
                {
                    _i++;
                    double inner = Sum();
                    if (_i >= _s.Length || _s[_i] != ')') throw new FormatException();
                    _i++;
                    return inner;
                }

                if (char.IsLetter(_s[_i]))
                {
                    int start = _i;
                    while (_i < _s.Length && char.IsLetter(_s[_i])) _i++;
                    string name = _s[start.._i];

                    if (name == "pi") return Math.PI;
                    if (name == "e")  return Math.E;

                    double arg = Atom();
                    return name switch
                    {
                        "sqrt" => Math.Sqrt(arg),
                        "sin"  => Math.Sin(arg * Math.PI / 180),
                        "cos"  => Math.Cos(arg * Math.PI / 180),
                        "tan"  => Math.Tan(arg * Math.PI / 180),
                        "log"  => Math.Log10(arg),
                        "ln"   => Math.Log(arg),
                        "abs"  => Math.Abs(arg),
                        _      => throw new FormatException(),
                    };
                }

                int from = _i;
                while (_i < _s.Length && (char.IsDigit(_s[_i]) || _s[_i] is '.' or ',')) _i++;
                if (from == _i) throw new FormatException();

                return double.Parse(Number(_s[from.._i]), CultureInfo.InvariantCulture);
            }

            /// <summary>
            /// Where the comma is the decimal mark (German, French, ...) "1,5" means one and a half,
            /// not fifteen; elsewhere it groups thousands. A point is a decimal mark everywhere.
            /// </summary>
            public static string Number(string token)
            {
                bool decimalComma = CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator == ",";
                return decimalComma ? token.Replace(',', '.') : token.Replace(",", string.Empty);
            }
        }

        // ── Conversions ──────────────────────────────────────────────────────

        private enum Quantity { Length, Mass, Volume, Data, Time, Speed, Temperature }

        /// <summary>Each unit by the names it can be typed as, and how many base units one of it is.</summary>
        private static readonly (string[] Names, Quantity Kind, double Factor, string Label)[] Units =
        {
            (new[] { "mm", "millimetre", "millimetres", "millimeter", "millimeters" }, Quantity.Length, 0.001, "mm"),
            (new[] { "cm", "centimetre", "centimetres", "centimeter", "centimeters" }, Quantity.Length, 0.01, "cm"),
            (new[] { "m", "metre", "metres", "meter", "meters" },                      Quantity.Length, 1, "m"),
            (new[] { "km", "kilometre", "kilometres", "kilometer", "kilometers" },     Quantity.Length, 1000, "km"),
            (new[] { "in", "inch", "inches", "\"" },                                   Quantity.Length, 0.0254, "in"),
            (new[] { "ft", "foot", "feet", "'" },                                      Quantity.Length, 0.3048, "ft"),
            (new[] { "yd", "yard", "yards" },                                          Quantity.Length, 0.9144, "yd"),
            (new[] { "mi", "mile", "miles" },                                          Quantity.Length, 1609.344, "mi"),

            (new[] { "mg", "milligram", "milligrams" },        Quantity.Mass, 0.001, "mg"),
            (new[] { "g", "gram", "grams" },                   Quantity.Mass, 1, "g"),
            (new[] { "kg", "kilogram", "kilograms", "kilo", "kilos" }, Quantity.Mass, 1000, "kg"),
            (new[] { "oz", "ounce", "ounces" },                Quantity.Mass, 28.349523125, "oz"),
            (new[] { "lb", "lbs", "pound", "pounds" },         Quantity.Mass, 453.59237, "lb"),
            (new[] { "st", "stone", "stones" },                Quantity.Mass, 6350.29318, "st"),

            (new[] { "ml", "millilitre", "millilitres", "milliliter", "milliliters" }, Quantity.Volume, 0.001, "ml"),
            (new[] { "l", "litre", "litres", "liter", "liters" },                      Quantity.Volume, 1, "L"),
            (new[] { "gal", "gallon", "gallons" },                                     Quantity.Volume, 3.785411784, "gal"),
            (new[] { "floz" },                                                         Quantity.Volume, 0.0295735295625, "fl oz"),
            (new[] { "cup", "cups" },                                                  Quantity.Volume, 0.2365882365, "cups"),

            (new[] { "b", "byte", "bytes" },          Quantity.Data, 1, "B"),
            (new[] { "kb", "kilobyte", "kilobytes" }, Quantity.Data, 1e3, "KB"),
            (new[] { "mb", "megabyte", "megabytes" }, Quantity.Data, 1e6, "MB"),
            (new[] { "gb", "gigabyte", "gigabytes" }, Quantity.Data, 1e9, "GB"),
            (new[] { "tb", "terabyte", "terabytes" }, Quantity.Data, 1e12, "TB"),
            (new[] { "kib" }, Quantity.Data, 1024, "KiB"),
            (new[] { "mib" }, Quantity.Data, 1048576, "MiB"),
            (new[] { "gib" }, Quantity.Data, 1073741824, "GiB"),

            (new[] { "ms", "millisecond", "milliseconds" },          Quantity.Time, 0.001, "ms"),
            (new[] { "s", "sec", "secs", "second", "seconds" },      Quantity.Time, 1, "s"),
            (new[] { "min", "mins", "minute", "minutes" },           Quantity.Time, 60, "min"),
            (new[] { "h", "hr", "hrs", "hour", "hours" },            Quantity.Time, 3600, "h"),
            (new[] { "day", "days" },                                Quantity.Time, 86400, "days"),
            (new[] { "week", "weeks" },                              Quantity.Time, 604800, "weeks"),

            (new[] { "kph", "kmh", "km/h" }, Quantity.Speed, 1 / 3.6, "km/h"),
            (new[] { "mph" },                Quantity.Speed, 0.44704, "mph"),
            (new[] { "m/s", "mps" },         Quantity.Speed, 1, "m/s"),

            (new[] { "c", "°c", "celsius" },    Quantity.Temperature, 0, "°C"),
            (new[] { "f", "°f", "fahrenheit" }, Quantity.Temperature, 0, "°F"),
            (new[] { "k", "kelvin" },           Quantity.Temperature, 0, "K"),
        };

        private static readonly Regex ConversionPattern = new(
            @"^\s*(?<n>-?[\d.,]+)\s*(?<from>[a-z°/""']+)\s+(?:in|to|as|into)\s+(?<to>[a-z°/""']+)\s*$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static (string Shown, string Value)? Convert(string text)
        {
            var m = ConversionPattern.Match(text);
            if (!m.Success) return null;

            if (!double.TryParse(Parser.Number(m.Groups["n"].Value), NumberStyles.Float,
                                 CultureInfo.InvariantCulture, out double amount)) return null;

            var from = Find(m.Groups["from"].Value);
            var to   = Find(m.Groups["to"].Value);
            if (from is null || to is null || from.Value.Kind != to.Value.Kind) return null;

            double result = from.Value.Kind == Quantity.Temperature
                ? FromKelvin(ToKelvin(amount, from.Value.Label), to.Value.Label)
                : amount * from.Value.Factor / to.Value.Factor;

            string value = Format(result);
            return ($"{Format(amount)} {from.Value.Label} = {value} {to.Value.Label}", value);
        }

        private static (Quantity Kind, double Factor, string Label)? Find(string name)
        {
            foreach (var unit in Units)
                if (unit.Names.Contains(name, StringComparer.OrdinalIgnoreCase))
                    return (unit.Kind, unit.Factor, unit.Label);
            return null;
        }

        private static double ToKelvin(double v, string unit) => unit switch
        {
            "°C" => v + 273.15,
            "°F" => (v - 32) * 5 / 9 + 273.15,
            _    => v,
        };

        private static double FromKelvin(double k, string unit) => unit switch
        {
            "°C" => k - 273.15,
            "°F" => (k - 273.15) * 9 / 5 + 32,
            _    => k,
        };
    }
}
