using System;
using System.Collections.Generic;
using System.IO;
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
    }

    public sealed class PackingItem
    {
        public string Product { get; set; }
        public int Target { get; set; }
        public List<CountEntry> Ledger { get; set; }

        public PackingItem() { Ledger = new List<CountEntry>(); }
        public int Actual { get { return Ledger.Sum(entry => entry.Delta); } }
    }

    public sealed class PackingBox
    {
        public string Order { get; set; }
        public string DispatchDigest { get; set; }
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
                const string prefix = "配货批次 ";
                if (!String.IsNullOrEmpty(DispatchDigest))
                    return DispatchDigest.Substring(0, Math.Min(12, DispatchDigest.Length));
                return Order.StartsWith(prefix, StringComparison.Ordinal) ? Order.Substring(prefix.Length) : Order;
            }
        }
        public string Label
        {
            get { return Occurrence <= 1 ? Number : String.Format("{0}（第 {1} 箱）", Number, Occurrence); }
        }
    }

    public sealed class PackingData
    {
        public List<PackingBox> Boxes { get; set; }
        public List<string> Imports { get; set; }

        public PackingData()
        {
            Boxes = new List<PackingBox>();
            Imports = new List<string>();
        }
    }

    internal sealed class PackingState
    {
        private static readonly XmlSerializer Serializer = new XmlSerializer(typeof(PackingData));
        private readonly string path;
        private readonly PackingData data;

        public IEnumerable<PackingBox> Boxes { get { return data.Boxes; } }

        internal IEnumerable<bool> DispatchCompletion()
        {
            // Older saves identify an import by its generated batch, or by the order number
            // when the import did not record the source file on each box.
            return data.Boxes.GroupBy(box => String.IsNullOrEmpty(box.DispatchDigest) ? "legacy:" + box.Order : box.DispatchDigest,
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

        public bool Import(DispatchImport import)
        {
            if (data.Imports.Contains(import.Digest))
                return false;
            var existing = new HashSet<Tuple<string, string, string, int>>(data.Boxes.Select(Key));
            foreach (var box in import.Boxes)
                if (!existing.Add(Key(box)))
                    throw new InvalidOperationException("配货单与已有箱任务重复：箱号 " + box.Label);
            foreach (var box in import.Boxes)
                box.DispatchDigest = import.Digest;
            data.Boxes.AddRange(import.Boxes);
            data.Imports.Add(import.Digest);
            SaveOrUndo(delegate
            {
                data.Imports.RemoveAt(data.Imports.Count - 1);
                data.Boxes.RemoveRange(data.Boxes.Count - import.Boxes.Count, import.Boxes.Count);
            });
            return true;
        }

        private static Tuple<string, string, string, int> Key(PackingBox box)
        {
            return Tuple.Create(box.Order, box.Store, box.Number, box.Occurrence);
        }

        public void Count(PackingBox box, PackingItem item, int delta, decimal? grams)
        {
            if (box.Completed.HasValue || !box.Items.Contains(item))
                throw new InvalidOperationException("当前规格无法登记。");
            if (delta == 0 || (long)item.Actual + delta < 0 || (long)item.Actual + delta > item.Target)
                throw new InvalidOperationException("登记后的数量须介于零和规格目标之间。");
            if (grams.HasValue && Math.Sign(grams.Value) != Math.Sign(delta))
                throw new InvalidOperationException("重量变化与操作方向不一致。");
            item.Ledger.Add(new CountEntry { Time = DateTime.UtcNow, Delta = delta, Grams = grams });
            SaveOrUndo(delegate { item.Ledger.RemoveAt(item.Ledger.Count - 1); });
        }

        public void Complete(PackingBox box)
        {
            if (box.Completed.HasValue)
                return;
            if (box.Items.Count == 0 || box.Items.Any(item => item.Actual != item.Target))
                throw new InvalidOperationException("每种规格均达到目标后才能完成装箱。");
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
