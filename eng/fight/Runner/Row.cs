using System;
using System.Globalization;
using System.Text;

namespace FightHost
{
    public sealed class Row
    {
        readonly StringBuilder _text = new StringBuilder("{");

        void Name(string name)
        {
            if (_text.Length > 1) _text.Append(',');
            _text.Append('"').Append(name).Append("\":");
        }

        public Row Add(string name, string value)
        {
            Name(name);
            _text.Append('"').Append(value.Replace("\\", "\\\\").Replace("\"", "'")).Append('"');
            return this;
        }

        public Row Add(string name, double value)
        {
            Name(name);
            _text.Append(value.ToString("0.######", CultureInfo.InvariantCulture));
            return this;
        }

        public override string ToString() => _text.ToString() + "}";
    }

    public static class Stats
    {
        public static double At(double[] values, double share)
        {
            var sorted = (double[])values.Clone();
            Array.Sort(sorted);
            var at = share * (sorted.Length - 1);
            var low = (int)at;
            return low + 1 == sorted.Length ? sorted[low] : sorted[low] + (sorted[low + 1] - sorted[low]) * (at - low);
        }

        public static double Median(double[] values) => At(values, 0.5);

        public static double Most(double[] values)
        {
            var most = 0d;
            foreach (var value in values) most = Math.Max(most, value);
            return most;
        }
    }
}
