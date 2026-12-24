namespace Skmr.Editor.Director.Rules
{
    /// <summary>
    /// Which operators work with which types. An i32 can be used wherever an f32 is needed, and a division always
    /// results in an f32, so that 1 / 2 is not 0. When calculating with a bool, true is 1 and false is 0.
    /// </summary>
    internal static class Operations
    {
        /// <returns>null if it is not a number</returns>
        public static Expression<float>? ToFloat(Expression value) => value switch
        {
            Expression<float> x => x,
            Expression<int> x => UnaryExpression<int, float>.Create(x, y => y),
            _ => null,
        };

        /// <summary>Also accepts a bool, true is 1 and false is 0</summary>
        /// <returns>null if it can not be used as a number</returns>
        public static Expression<float>? ToTrack(Expression value) => value is Expression<bool> x ? UnaryExpression<bool, float>.Create(x, y => y ? 1 : 0) : ToFloat(value);

        public static Expression<bool> IsPositive(Expression<float> value) => UnaryExpression<float, bool>.Create(value, x => x > 0);

        public static Expression Negate(Position position, Expression value) => value switch
        {
            Expression<int> x => UnaryExpression<int, int>.Create(x, y => ToInteger(-(long)y)),
            Expression<float> x => UnaryExpression<float, float>.Create(x, y => -y),
            Expression<TimeSpan> x => UnaryExpression<TimeSpan, TimeSpan>.Create(x, y => -y),
            _ => throw new RuleException(position, $"'-' does not work with {value.TypeName}"),
        };

        public static Expression Not(Position position, Expression value) => value is Expression<bool> x
            ? UnaryExpression<bool, bool>.Create(x, y => !y)
            : throw new RuleException(position, $"'!' does not work with {value.TypeName}");

        public static Expression Combine(Position position, string symbol, Expression left, Expression right)
        {
            var result = symbol switch
            {
                "&&" when left is Expression<bool> x && right is Expression<bool> y => BinaryExpression<bool, bool, bool>.Create(x, y, (a, b) => a & b),
                "||" when left is Expression<bool> x && right is Expression<bool> y => BinaryExpression<bool, bool, bool>.Create(x, y, (a, b) => a | b),
                "+" or "-" or "*" or "/" => Calculate(symbol, left, right),
                "==" or "!=" or "<" or "<=" or ">" or ">=" => Compare(symbol, left, right),
                _ => null,
            };
            return result ?? throw new RuleException(position, $"'{symbol}' does not work with {left.TypeName} and {right.TypeName}");
        }

        private static Expression? Calculate(string symbol, Expression left, Expression right)
        {
            if (left is Expression<int> i && right is Expression<int> j && symbol != "/")
            {
                return Known<int, int, int>(i, j, (a, b) => ToInteger(symbol switch { "+" => (long)a + b, "-" => (long)a - b, _ => (long)a * b }));
            }
            if (left is Expression<TimeSpan> s && right is Expression<TimeSpan> t)
            {
                return symbol switch
                {
                    "+" => Known<TimeSpan, TimeSpan, TimeSpan>(s, t, (a, b) => ToDuration(a.TotalSeconds + b.TotalSeconds)),
                    "-" => Known<TimeSpan, TimeSpan, TimeSpan>(s, t, (a, b) => ToDuration(a.TotalSeconds - b.TotalSeconds)),
                    "/" => Known<TimeSpan, TimeSpan, float>(s, t, (a, b) => b == TimeSpan.Zero ? null : (float)(a / b)),
                    _ => null,
                };
            }
            if (left is Expression<TimeSpan> duration && ToFloat(right) is { } factor)
            {
                return symbol switch
                {
                    "*" => Known<TimeSpan, float, TimeSpan>(duration, factor, (a, b) => ToDuration(a.TotalSeconds * b)),
                    "/" => Known<TimeSpan, float, TimeSpan>(duration, factor, (a, b) => ToDuration(a.TotalSeconds / b)),
                    _ => null,
                };
            }
            if (symbol == "*" && right is Expression<TimeSpan>) return Calculate(symbol, right, left);

            if (ToTrack(left) is not { } x || ToTrack(right) is not { } y) return null;
            return Known<float, float, float>(x, y, (a, b) => symbol switch
            {
                "+" => a + b,
                "-" => a - b,
                "*" => a * b,
                _ => b == 0 ? null : a / b,
            });
        }

        private static Expression? Compare(string symbol, Expression left, Expression right)
        {
            if (left is Expression<int> i && right is Expression<int> j) return Compare(symbol, i, j);
            if (left is Expression<TimeSpan> s && right is Expression<TimeSpan> t) return Compare(symbol, s, t);
            if (left is Expression<bool> p && right is Expression<bool> q) return symbol is "==" or "!=" ? Compare(symbol, p, q) : null;
            return ToFloat(left) is { } x && ToFloat(right) is { } y ? Compare(symbol, x, y) : null;
        }

        private static Expression<bool> Compare<T>(string symbol, Expression<T> left, Expression<T> right) where T : struct, IComparable<T>
        {
            return Known<T, T, bool>(left, right, (a, b) =>
            {
                var order = a.CompareTo(b);
                return symbol switch { "==" => order == 0, "!=" => order != 0, "<" => order < 0, "<=" => order <= 0, ">" => order > 0, _ => order >= 0 };
            });
        }

        // Unknown if one of the values is unknown
        private static Expression<TResult> Known<T1, T2, TResult>(Expression<T1> left, Expression<T2> right, Func<T1, T2, TResult?> calculate)
            where T1 : struct where T2 : struct where TResult : struct
        {
            return BinaryExpression<T1, T2, TResult>.Create(left, right, (a, b) => a is { } x && b is { } y ? calculate(x, y) : null);
        }

        // Results that are too large are unknown
        private static int? ToInteger(long value) => value is >= int.MinValue and <= int.MaxValue ? (int)value : null;
        private static TimeSpan? ToDuration(double seconds) => Math.Abs(seconds) < TimeSpan.MaxValue.TotalSeconds / 1000 ? TimeSpan.FromSeconds(seconds) : null;
    }
}
