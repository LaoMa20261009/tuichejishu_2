using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace TuichePacking
{
    internal sealed class ProductSpec
    {
        private static readonly Regex WeightRange = new Regex(
            @"(?<![\d.])([0-9]+(?:\.[0-9]+)?)\s*[-–—~～至]\s*([0-9]+(?:\.[0-9]+)?)\s*[gG克]",
            RegexOptions.CultureInvariant);

        internal string Name;
        internal string Rope;
        internal decimal Minimum;
        internal decimal Maximum;
        internal bool HasRange { get { return Minimum >= 1 && Maximum >= Minimum && Maximum <= 10000000; } }

        internal static ProductSpec From(string product)
        {
            var result = new ProductSpec { Name = product, Rope = "" };
            var match = WeightRange.Match(product);
            if (!match.Success
                || !Decimal.TryParse(match.Groups[1].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out result.Minimum)
                || !Decimal.TryParse(match.Groups[2].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out result.Maximum)
                || !result.HasRange)
                return result;

            string sex = product.Contains("母蟹") ? "母蟹" : product.Contains("公蟹") ? "公蟹" : "";
            if (result.Minimum == 165 && result.Maximum == 185) { result.Rope = "白绳"; result.Name = "3.5两" + sex; }
            if (result.Minimum == 140 && result.Maximum == 160) { result.Rope = "绿绳"; result.Name = "3.0两" + sex; }
            if (result.Minimum == 115 && result.Maximum == 135) { result.Rope = "红绳"; result.Name = "2.5两" + sex; }
            if (result.Minimum == 90 && result.Maximum == 110) result.Name = "2.0两" + sex;
            if (product.Contains("白绳")) result.Rope = "白绳";
            if (product.Contains("绿绳")) result.Rope = "绿绳";
            if (product.Contains("红绳")) result.Rope = "红绳";
            return result;
        }

        internal string RuleName
        {
            get
            {
                if (Rope == "白绳") return "规则一";
                if (Rope == "绿绳") return "规则二";
                if (Rope == "红绳") return "规则三";
                return "规格";
            }
        }

        internal string ShortName { get { return Rope.Length == 0 ? Name : Rope + " · " + Name; } }

        internal int InferCount(decimal grams, decimal tolerance)
        {
            if (!HasRange || Math.Abs(grams) <= tolerance)
                return 0;
            var change = Math.Abs(grams);
            var first = Math.Max(1, Decimal.Ceiling((change - tolerance) / Maximum));
            var last = Decimal.Floor((change + tolerance) / Minimum);
            return first == last && first <= 999999 ? (int)first * Math.Sign(grams) : 0;
        }
    }

    internal static class ScaleProtocol
    {
        internal static IEnumerable<decimal> Read(ref string buffer, string incoming)
        {
            var lines = (buffer + incoming).Split('\r', '\n');
            buffer = lines[lines.Length - 1];
            if (buffer.Length > 128)
                buffer = "";
            var values = new List<decimal>();
            for (var index = 0; index < lines.Length - 1; index++)
            {
                decimal value;
                var line = lines[index].Trim().TrimEnd('g', 'G').Trim();
                if (Decimal.TryParse(line, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out value) && Math.Abs(value) <= 10000000)
                    values.Add(value);
            }
            return values;
        }
    }

    internal sealed class ScaleReading
    {
        private static readonly TimeSpan SampleTimeout = TimeSpan.FromSeconds(1);
        private readonly Queue<decimal> samples = new Queue<decimal>();
        private DateTime stableSince;
        private DateTime latest;
        private decimal stableAnchor;
        internal decimal Value { get; private set; }
        internal bool Online { get { return samples.Count > 0 && DateTime.UtcNow - latest <= SampleTimeout; } }
        internal bool Stable { get { return Online && stableSince != default(DateTime) && latest - stableSince >= TimeSpan.FromMilliseconds(350); } }
        internal decimal Tolerance { get; set; }

        internal ScaleReading() { Tolerance = 0.05m; }

        internal void Accept(decimal value, DateTime now)
        {
            if (now - latest > SampleTimeout)
                Reset();
            latest = now;
            samples.Enqueue(value);
            if (samples.Count > 5)
                samples.Dequeue();
            Value = samples.Average();
            if (samples.Count >= 3 && samples.Max() - samples.Min() <= Tolerance)
            {
                if (stableSince == default(DateTime) || Math.Abs(Value - stableAnchor) > Tolerance)
                {
                    stableAnchor = Value;
                    stableSince = now;
                }
            }
            else
                stableSince = default(DateTime);
        }

        internal void Reset()
        {
            samples.Clear();
            latest = stableSince = default(DateTime);
        }
    }
}
