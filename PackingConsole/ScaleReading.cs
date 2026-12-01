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

        private static readonly Regex RopeColor = new Regex(@"([白绿红黄蓝紫黑橙粉棕灰青])色?绳", RegexOptions.CultureInvariant);
        private static readonly Regex LiangRange = new Regex(@"[0-9]+(?:\.[0-9]+)?\s*[-–—~～至]\s*[0-9]+(?:\.[0-9]+)?\s*两",
            RegexOptions.CultureInvariant);
        private static readonly Regex NominalWeight = new Regex(@"([0-9]+(?:\.[0-9]+)?)\s*两", RegexOptions.CultureInvariant);
        internal string Name;
        internal string Rope;
        internal decimal Minimum;
        internal decimal Maximum;
        internal bool HasRange { get { return Minimum >= 1 && Maximum >= Minimum && Maximum <= 10000000; } }

        internal static ProductSpec From(string product)
        {
            var rope = RopeColor.Match(product);
            var result = new ProductSpec { Name = product, Rope = rope.Success ? rope.Groups[1].Value + "绳" : "" };
            var range = WeightRange.Match(product);
            if (range.Success)
            {
                Decimal.TryParse(range.Groups[1].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out result.Minimum);
                Decimal.TryParse(range.Groups[2].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out result.Maximum);
            }

            string sex = product.Contains("母蟹") ? "母蟹" : product.Contains("公蟹") ? "公蟹" : "";
            string nominal = "";
            string inferredRope = "";
            if (result.Minimum == 165 && result.Maximum == 185) { inferredRope = "白绳"; nominal = "3.5两"; }
            if (result.Minimum == 140 && result.Maximum == 160) { inferredRope = "绿绳"; nominal = "3.0两"; }
            if (result.Minimum == 115 && result.Maximum == 135) { inferredRope = "红绳"; nominal = "2.5两"; }
            if (result.Minimum == 90 && result.Maximum == 110) nominal = "2.0两";
            var writtenNominal = NominalWeight.Match(LiangRange.Replace(product, ""));
            if (writtenNominal.Success)
                nominal = writtenNominal.Groups[1].Value + "两";
            if (result.Rope.Length == 0)
                result.Rope = inferredRope;
            if (nominal.Length > 0)
                result.Name = nominal + sex;
            else if (sex.Length > 0 && result.HasRange)
                result.Name = sex;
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

        internal string Details
        {
            get { return HasRange ? String.Format(CultureInfo.InvariantCulture, "{0} {1:0.##}–{2:0.##}g", Name, Minimum, Maximum) : Name; }
        }

    }

    internal sealed class ScaleReading
    {
        private static readonly TimeSpan SampleTimeout = TimeSpan.FromMilliseconds(1500);
        private readonly Queue<decimal> samples = new Queue<decimal>();
        private DateTime stableSince;
        private DateTime latest;
        private decimal stableAnchor;
        private bool? deviceStable;
        internal ScaleSample Reported { get; private set; }
        internal decimal Value { get; private set; }
        internal bool Online { get { return latest != default(DateTime) && DateTime.UtcNow - latest <= SampleTimeout; } }
        internal bool HasWeight { get { return Online && (Reported == null || Reported.Grams.HasValue); } }
        internal bool Stable { get { return HasWeight && (deviceStable ?? (stableSince != default(DateTime)
            && latest - stableSince >= TimeSpan.FromMilliseconds(350))); } }
        internal decimal Tolerance { get; set; }

        internal ScaleReading() { Tolerance = 0.05m; }

        internal void Report(ScaleSample sample, DateTime now)
        {
            if (sample.Format == ScaleFormat.PlainText && sample.Grams.HasValue)
                Accept(sample.Grams.Value, now);
            else
            {
                samples.Clear();
                stableSince = default(DateTime);
                latest = now;
                deviceStable = sample.Stable;
                if (sample.Grams.HasValue)
                    Value = sample.Grams.Value;
            }
            Reported = sample;
        }

        internal void Accept(decimal value, DateTime now)
        {
            if (now - latest > SampleTimeout)
                Reset();
            latest = now;
            deviceStable = null;
            Reported = null;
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
            Reported = null;
            deviceStable = null;
        }
    }
}
