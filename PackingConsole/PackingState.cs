using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Xml;
using System.Xml.Serialization;

namespace TuichePacking
{
    public sealed class CountEntry
    {
        public DateTime Time { get; set; }
        public int Delta { get; set; }
        public decimal? Grams { get; set; }
        public decimal[] SimulatedUnits { get; set; }
        public decimal? CumulativeGrams { get; set; }
    }

    public sealed class PackingItem
    {
        public string Product { get; set; }
        public int Target { get; set; }
        public ProductSpec ConfiguredSpec { get; set; }

        internal ProductSpec Spec
        {
            get
            {
                if (ConfiguredSpec == null)
                    return ProductSpec.From(Product);
                ConfiguredSpec.Fallback = Product;
                return ConfiguredSpec;
            }
        }
        public List<CountEntry> Ledger { get; set; }

        public PackingItem() { Ledger = new List<CountEntry>(); }
        public int Actual { get { return Ledger.Sum(entry => entry.Delta); } }
    }

    public sealed class PackingBox
    {
        public string Order { get; set; }
        public string DispatchDigest { get; set; }
        public string SavedDispatchNumber { get; set; }
        public string Store { get; set; }
        public string Number { get; set; }
        public int Occurrence { get; set; }
        public DateTime? Completed { get; set; }
        public List<PackingItem> Items { get; set; }

        public PackingBox() { Items = new List<PackingItem>(); }
        public long Actual { get { return Items.Sum(item => (long)item.Actual); } }
        public long Target { get { return Items.Sum(item => (long)item.Target); } }

        internal string DispatchNumber
        {
            get
            {
                if (!String.IsNullOrEmpty(SavedDispatchNumber))
                    return SavedDispatchNumber;
                const string prefix = "配货批次 ";
                if (!String.IsNullOrEmpty(DispatchDigest))
                    return DispatchDigest.Substring(0, Math.Min(12, DispatchDigest.Length));
                return Order.StartsWith(prefix, StringComparison.Ordinal) ? Order.Substring(prefix.Length) : Order;
            }
        }
        public string Label
        {
            get { return Number; }
        }
    }

    public sealed class PackingData
    {
        public List<PackingBox> Boxes { get; set; }
        public List<string> Imports { get; set; }
        public List<SpecRule> SpecRules { get; set; }

        public PackingData()
        {
            Boxes = new List<PackingBox>();
            Imports = new List<string>();
            SpecRules = new List<SpecRule>();
        }
    }

    public sealed class SpecRule
    {
        public string SourceKey { get; set; }
        public ProductSpec Spec { get; set; }
    }

    internal sealed class PackingState
    {
        private static readonly XmlSerializer Serializer = new XmlSerializer(typeof(PackingData));
        private readonly string path;
        private readonly PackingData data;

        public IEnumerable<PackingBox> Boxes { get { return data.Boxes; } }
        internal IEnumerable<SpecRule> SpecRules { get { return data.SpecRules; } }

        internal IEnumerable<bool> DispatchCompletion()
        {
            return data.Boxes.GroupBy(box => !String.IsNullOrEmpty(box.SavedDispatchNumber) ? "number:" + box.SavedDispatchNumber
                : !String.IsNullOrEmpty(box.DispatchDigest) ? "digest:" + box.DispatchDigest : "legacy:" + box.Order,
                StringComparer.Ordinal).Select(dispatch => dispatch.All(box => box.Completed.HasValue));
        }

        public static string DefaultPath
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "TuichePacking", "packing-winforms.xml");
            }
        }

        private PackingState(string path, PackingData data)
        {
            this.path = path;
            this.data = data;
        }

        public static PackingState Open(string path)
        {
            if (!File.Exists(path))
                return new PackingState(path, new PackingData());
            using (var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit }))
                return new PackingState(path, (PackingData)Serializer.Deserialize(reader));
        }

        internal static void PrepareNumbers(DispatchImport import, IEnumerable<PackingBox> existing)
        {
            var numbers = new HashSet<string>(existing.Select(box => box.DispatchNumber), StringComparer.Ordinal);
            var orders = import.Orders().ToArray();
            var prepared = new HashSet<string>(StringComparer.Ordinal);
            bool valid = true;
            foreach (var order in orders)
            {
                string number = order.First().SavedDispatchNumber;
                if (String.IsNullOrEmpty(number) || order.Any(box => box.SavedDispatchNumber != number)
                    || numbers.Contains(number) || !prepared.Add(number))
                {
                    valid = false;
                    break;
                }
            }
            if (valid)
                return;

            var stamp = DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
            string candidate = stamp;
            int sequence = 1;
            foreach (var order in orders)
            {
                while (!numbers.Add(candidate))
                    candidate = stamp + "-" + (++sequence).ToString("00", CultureInfo.InvariantCulture);
                foreach (var box in order)
                    box.SavedDispatchNumber = candidate;
            }
        }

        internal static string BoxTotals(IEnumerable<PackingBox> boxes)
        {
            return String.Join("    ", boxes.GroupBy(box => box.Number).Select(group =>
                String.Format("箱号 {0}：{1} 箱 / {2} 只", group.Key, group.Count(), group.Sum(box => box.Target))));
        }

        public bool Import(DispatchImport import)
        {
            if (data.Imports.Contains(import.Digest))
                return false;
            var existing = new HashSet<Tuple<string, string, string, int>>(data.Boxes.Select(Key));
            foreach (var box in import.Boxes)
                if (!existing.Add(Key(box)))
                    throw new InvalidOperationException("配货单与已有箱任务重复：箱号 " + box.Label);
            PrepareNumbers(import, data.Boxes);
            foreach (var box in import.Boxes)
                box.DispatchDigest = import.Digest;
            var previousRules = data.SpecRules;
            if (import.SpecRules != null)
                data.SpecRules = import.SpecRules;
            data.Boxes.AddRange(import.Boxes);
            data.Imports.Add(import.Digest);
            SaveOrUndo(delegate
            {
                data.Imports.RemoveAt(data.Imports.Count - 1);
                data.Boxes.RemoveRange(data.Boxes.Count - import.Boxes.Count, import.Boxes.Count);
                data.SpecRules = previousRules;
            });
            return true;
        }

        private static Tuple<string, string, string, int> Key(PackingBox box)
        {
            return Tuple.Create(box.Order, box.Store, box.Number, box.Occurrence);
        }

        public void Count(PackingBox box, PackingItem item, int delta, decimal? grams)
        {
            Record(box, item, new CountEntry { Time = DateTime.UtcNow, Delta = delta, Grams = grams });
        }

        internal void Simulate(PackingBox box, PackingItem item, int delta, Random generator)
        {
            ValidateCount(box, item, delta);
            var spec = item.Spec;
            if (!spec.HasRange)
                throw new InvalidOperationException("当前规格缺少克重范围。请在导入预览左侧填写。");
            var entry = new CountEntry { Time = DateTime.UtcNow, Delta = delta };
            decimal difference = 0;
            if (delta > 0)
            {
                entry.SimulatedUnits = new decimal[delta];
                for (int i = 0; i < delta; i++)
                {
                    entry.SimulatedUnits[i] = Sample(spec, generator);
                    difference += entry.SimulatedUnits[i];
                }
            }
            else
            {
                int skipped = 0;
                int needed = -delta;
                // Remove the most recently placed simulated units first.
                foreach (var previous in item.Ledger.AsEnumerable().Reverse())
                {
                    if (previous.Delta < 0)
                    {
                        skipped -= previous.Delta;
                        continue;
                    }
                    int available = previous.Delta - skipped;
                    skipped = Math.Max(0, -available);
                    int take = Math.Min(needed, Math.Max(0, available));
                    for (int i = 0; i < take; i++)
                        difference -= previous.SimulatedUnits != null
                            ? previous.SimulatedUnits[available - i - 1]
                            : previous.Grams.HasValue ? previous.Grams.Value / previous.Delta : Sample(spec, generator);
                    needed -= take;
                    if (needed == 0)
                        break;
                }
            }
            entry.Grams = difference;
            var previousTotal = item.Ledger.LastOrDefault();
            entry.CumulativeGrams = item.Actual + delta == 0 ? 0
                : Math.Max(0, (previousTotal == null ? 0 : previousTotal.CumulativeGrams
                    ?? item.Ledger.Sum(row => row.Grams ?? 0)) + difference);
            Record(box, item, entry);
        }

        private static decimal Sample(ProductSpec spec, Random generator)
        {
            var value = spec.Minimum + (spec.Maximum - spec.Minimum) * (decimal)generator.NextDouble();
            return Math.Max(spec.Minimum, Math.Min(spec.Maximum, Math.Round(value, 2)));
        }

        private static void ValidateCount(PackingBox box, PackingItem item, int delta)
        {
            if (box.Completed.HasValue || !box.Items.Contains(item))
                throw new InvalidOperationException("当前规格无法登记。");
            if (delta == 0 || (long)item.Actual + delta < 0 || (long)item.Actual + delta > item.Target)
                throw new InvalidOperationException("登记后的数量须介于零和规格目标之间。");
        }

        private void Record(PackingBox box, PackingItem item, CountEntry entry)
        {
            ValidateCount(box, item, entry.Delta);
            if (entry.Grams.HasValue && Math.Sign(entry.Grams.Value) != Math.Sign(entry.Delta))
                throw new InvalidOperationException("重量变化与操作方向不一致。");
            item.Ledger.Add(entry);
            SaveOrUndo(delegate { item.Ledger.RemoveAt(item.Ledger.Count - 1); });
        }

        internal void ClearBox(PackingBox box)
        {
            var completed = box.Completed;
            var previous = box.Items.Select(item => item.Ledger).ToArray();
            box.Completed = null;
            foreach (var item in box.Items)
                item.Ledger = new List<CountEntry>();
            SaveOrUndo(delegate
            {
                box.Completed = completed;
                for (int i = 0; i < previous.Length; i++)
                    box.Items[i].Ledger = previous[i];
            });
        }

        public void Complete(PackingBox box)
        {
            if (!data.Boxes.Contains(box) || box.Items.Count == 0)
                throw new InvalidOperationException("请选择有效的箱任务。");
            if (box.Completed.HasValue)
                return;
            box.Completed = DateTime.UtcNow;
            SaveOrUndo(delegate { box.Completed = null; });
        }

        private void SaveOrUndo(Action rollback)
        {
            try
            {
                var temporary = path + ".tmp";
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                try
                {
                    using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write))
                    {
                        Serializer.Serialize(stream, data);
                        stream.Flush(true);
                    }
                    if (File.Exists(path))
                        File.Replace(temporary, path, path + ".bak");
                    else
                        File.Move(temporary, path);
                }
                finally
                {
                    if (File.Exists(temporary))
                        File.Delete(temporary);
                }
            }
            catch
            {
                rollback();
                throw;
            }
        }
    }
}
