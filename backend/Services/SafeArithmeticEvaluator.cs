using System.Globalization;

namespace VoiceTracker.Api.Services;

public static class SafeArithmeticEvaluator
{
    private const int MaxLength = 100;
    private const int MaxDepth = 16;

    public static bool TryEvaluate(string? formula, out decimal result, out string? error)
    {
        result = 0m;
        error = null;

        if (string.IsNullOrWhiteSpace(formula))
        {
            error = "Formula is empty.";
            return false;
        }

        var trimmed = formula.Trim();
        if (trimmed.Length > MaxLength)
        {
            error = "Formula is too long.";
            return false;
        }

        foreach (var ch in trimmed)
        {
            if (!(char.IsAsciiDigit(ch) || ch is '.' or '+' or '-' or '*' or '/' or '(' or ')' or ' '))
            {
                error = $"Disallowed character '{ch}' in formula.";
                return false;
            }
        }

        try
        {
            var parser = new Parser(trimmed);
            var raw = parser.ParseExpression(depth: 0);
            parser.SkipWhitespace();

            if (!parser.IsAtEnd)
            {
                error = "Unexpected trailing characters in formula.";
                return false;
            }

            result = Math.Round(raw, 2, MidpointRounding.AwayFromZero);
            return true;
        }
        catch (Exception ex) when (ex is FormatException or DivideByZeroException or OverflowException or InvalidOperationException)
        {
            error = ex.Message;
            return false;
        }
    }

    private ref struct Parser(string input)
    {
        private readonly string _input = input;
        private int _pos = 0;

        public readonly bool IsAtEnd => _pos >= _input.Length;

        public void SkipWhitespace()
        {
            while (_pos < _input.Length && _input[_pos] == ' ')
                _pos++;
        }

        public decimal ParseExpression(int depth)
        {
            if (depth > MaxDepth)
                throw new InvalidOperationException("Formula nesting is too deep.");

            var value = ParseTerm(depth);

            while (true)
            {
                SkipWhitespace();
                if (Match('+'))
                    value += ParseTerm(depth);
                else if (Match('-'))
                    value -= ParseTerm(depth);
                else
                    break;
            }

            return value;
        }

        private decimal ParseTerm(int depth)
        {
            var value = ParseFactor(depth);

            while (true)
            {
                SkipWhitespace();
                if (Match('*'))
                {
                    value *= ParseFactor(depth);
                }
                else if (Match('/'))
                {
                    var divisor = ParseFactor(depth);
                    if (divisor == 0m)
                        throw new DivideByZeroException("Division by zero.");
                    value /= divisor;
                }
                else
                {
                    break;
                }
            }

            return value;
        }

        private decimal ParseFactor(int depth)
        {
            if (depth > MaxDepth)
                throw new InvalidOperationException("Formula nesting is too deep.");

            SkipWhitespace();
            if (Match('+'))
                return ParseFactor(depth + 1);
            if (Match('-'))
                return -ParseFactor(depth + 1);

            if (Match('('))
            {
                var inner = ParseExpression(depth + 1);
                SkipWhitespace();
                if (!Match(')'))
                    throw new FormatException("Missing closing parenthesis.");
                return inner;
            }

            return ParseNumber();
        }

        private decimal ParseNumber()
        {
            SkipWhitespace();
            var start = _pos;
            var dotSeen = false;

            while (_pos < _input.Length)
            {
                var ch = _input[_pos];
                if (char.IsAsciiDigit(ch))
                {
                    _pos++;
                }
                else if (ch == '.' && !dotSeen)
                {
                    dotSeen = true;
                    _pos++;
                }
                else
                {
                    break;
                }
            }

            if (_pos == start || (_pos == start + 1 && _input[start] == '.'))
                throw new FormatException("Expected a number.");

            var slice = _input.AsSpan(start, _pos - start);
            if (!decimal.TryParse(slice, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number))
                throw new FormatException($"Invalid number '{slice.ToString()}'.");

            return number;
        }

        private bool Match(char expected)
        {
            if (_pos < _input.Length && _input[_pos] == expected)
            {
                _pos++;
                return true;
            }
            return false;
        }
    }
}