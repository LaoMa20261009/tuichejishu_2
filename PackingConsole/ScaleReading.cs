using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace TuichePacking
{
    public sealed class ProductSpec
    {
        private static readonly Regex WeightRange = new Regex(
            @"(?<![\d.])([0-9]+(?:\.[0-9]+)?)\s*[-–—~～至]\s*([0-9]+(?:\.[0-9]+)?)\s*[gG克]",
            RegexOptions.CultureInvariant);

        private static readonly Regex RopeColor = new Regex(@"([白绿红黄蓝紫黑橙粉棕灰青])色?绳", RegexOptions.CultureInvariant);
        private static readonly Regex LiangRange = new Regex(@"[0-9]+(?:\.[0-9]+)?\s*[-–—~～至]\s*[0-9]+(?:\.[0-9]+)?\s*两",
            RegexOptions.CultureInvariant);
        private static readonly Regex NominalWeight = new Regex(@"([0-9]+(?:\.[0-9]+)?)\s*两", RegexOptions.CultureInvariant);
        public string Sex { get; set; }
        public decimal? Liang { get; set; }
        public string Rope { get; set; }
        public decimal Minimum { get; set; }
        public decimal Maximum { get; set; }
        internal string Fallback;
        internal string Name
        {
            get { return Liang.HasValue ? Liang.Value.ToString("0.0#", CultureInfo.InvariantCulture) + "两" + Sex
                : !String.IsNullOrEmpty(Sex) ? Sex : Fallback; }
        }
        internal bool HasRange { get { return Minimum >= 1 && Maximum >= Minimum && Maximum <= 10000000; } }
        internal decimal Midpoint { get { return (Minimum + Maximum) / 2; } }
        internal string DimensionsKey
        {
            get { return String.Join("|", Sex, Liang.HasValue ? KeyNumber(Liang.Value) : "", KeyNumber(Minimum), KeyNumber(Maximum)); }
        }
        internal string SourceKey
        {
            get { return DimensionsKey + "|" + Rope + "|" + (Liang.HasValue || HasRange ? "" : Fallback); }
        }

        private static string KeyNumber(decimal value)
        {
            return value.ToString("G29", CultureInfo.InvariantCulture);
        }

        internal ProductSpec Copy()
        {
            return (ProductSpec)MemberwiseClone();
        }

        internal static ProductSpec From(string product)
        {
            var rope = RopeColor.Match(product);
            var result = new ProductSpec { Fallback = product, Rope = rope.Success ? rope.Groups[1].Value + "绳" : "" };
            var range = WeightRange.Match(product);
            if (range.Success)
            {
                decimal minimum, maximum;
                Decimal.TryParse(range.Groups[1].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out minimum);
                Decimal.TryParse(range.Groups[2].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out maximum);
                result.Minimum = minimum;
                result.Maximum = maximum;
            }

            result.Sex = product.Contains("母蟹") ? "母蟹" : product.Contains("公蟹") ? "公蟹" : "";
            string inferredRope = "";
            if (result.Minimum == 165 && result.Maximum == 185) { inferredRope = "白绳"; result.Liang = 3.5m; }
            if (result.Minimum == 140 && result.Maximum == 160) { inferredRope = "绿绳"; result.Liang = 3.0m; }
            if (result.Minimum == 115 && result.Maximum == 135) { inferredRope = "红绳"; result.Liang = 2.5m; }
            if (result.Minimum == 90 && result.Maximum == 110) result.Liang = 2.0m;
            var writtenNominal = NominalWeight.Match(LiangRange.Replace(product, ""));
            if (writtenNominal.Success)
            {
                decimal nominal;
                if (Decimal.TryParse(writtenNominal.Groups[1].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out nominal))
                    result.Liang = nominal;
            }
            if (!result.Liang.HasValue && result.HasRange)
                result.Liang = (result.Minimum + result.Maximum) / 100m;
            if (result.Rope.Length == 0)
                result.Rope = inferredRope;
            return result;
        }

        internal string ShortName { get { return Rope.Length == 0 ? Name : Rope + " · " + Name; } }

        internal string Details
        {
            get { return HasRange ? String.Format(CultureInfo.InvariantCulture, "{0} {1:0.##}–{2:0.##}g", Name, Minimum, Maximum) : Name; }
        }

    }

    internal sealed class AutomaticPacking
    {
        private static readonly TimeSpan SettleTime = TimeSpan.FromMilliseconds(650);
        private static readonly TimeSpan SampleTimeout = TimeSpan.FromMilliseconds(1500);
        private decimal? reference, attempted;
        private decimal candidate;
        private DateTime candidateSince, lastSample;

        internal bool HasReference { get { return reference.HasValue; } }

        internal decimal? Observe(ScaleSample sample, DateTime now, decimal driftTolerance, decimal unitGrams)
        {
            if (lastSample != default(DateTime) && now - lastSample > SampleTimeout)
                Reset();
            lastSample = now;
            if (!sample.Grams.HasValue)
            {
                Reset();
                return null;
            }
            if (sample.Stable == false)
            {
                candidateSince = default(DateTime);
                return null;
            }

            decimal grams = sample.Grams.Value;
            // Limit the tolerance for tiny specifications so a whole unit is always detectable.
            decimal tolerance = Math.Min(unitGrams / 4, Math.Max(5m, driftTolerance));
            if (candidateSince == default(DateTime) || Math.Abs(grams - candidate) > tolerance)
            {
                candidate = grams;
                candidateSince = now;
                return null;
            }
            if (now - candidateSince < SettleTime)
                return null;
            if (!reference.HasValue)
            {
                Commit(grams);
                return null;
            }

            decimal difference = grams - reference.Value;
            if (Math.Abs(difference) < unitGrams / 2)
            {
                attempted = null;
                return null;
            }
            if (attempted.HasValue && Math.Abs(grams - attempted.Value) <= tolerance)
                return null;
            attempted = grams;
            return difference;
        }

        internal void Commit(decimal grams)
        {
            reference = grams;
            attempted = null;
        }

        internal void Reset()
        {
            reference = attempted = null;
            candidateSince = lastSample = default(DateTime);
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
