using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using ExcelDataReader;

namespace TuichePacking
{
    internal sealed class DispatchImport
    {
        private const int MaximumBytes = 20 * 1024 * 1024;
        private static readonly string[] Required = { "商品名称", "门店名称", "配货数量", "箱号", "绳色" };
        public List<PackingBox> Boxes { get; private set; }
        public string Digest { get; private set; }
        private bool hasSourceOrders;
        internal List<SpecRule> SpecRules { get; set; }

        internal IEnumerable<IGrouping<Tuple<string, string>, PackingBox>> Orders()
        {
            return Boxes.GroupBy(box => Tuple.Create(box.Store, hasSourceOrders ? box.Order : ""));
        }

        public static DispatchImport Read(string path)
        {
            var extension = Path.GetExtension(path).ToLowerInvariant();
            if (extension != ".csv" && extension != ".xls" && extension != ".xlsx")
                throw new InvalidDataException("请选择 CSV、XLS 或 XLSX 配货单。");
            using (var file = File.OpenRead(path))
            {
                if (file.Length == 0 || file.Length > MaximumBytes)
                    throw new InvalidDataException("文件不能为空，且不得超过 20 MB。");
                if (extension == ".xlsx")
                {
                    using (var archive = new ZipArchive(file, ZipArchiveMode.Read, true))
                    {
                        long expanded = 0;
                        foreach (var entry in archive.Entries)
                        {
                            if (entry.Length > 100L * 1024 * 1024 - expanded)
                                throw new InvalidDataException("Excel 解压后不得超过 100 MB。");
                            expanded += entry.Length;
                        }
                    }
                    file.Position = 0;
                }
                using (var reader = extension == ".csv"
                    ? ExcelReaderFactory.CreateCsvReader(file, new ExcelReaderConfiguration
                    {
                        AutodetectSeparators = new[] { ',' },
                        FallbackEncoding = Encoding.GetEncoding("GB18030"),
                        AnalyzeInitialCsvRows = 1
                    })
                    : ExcelReaderFactory.CreateReader(file))
                    return Parse(reader);
            }
        }

        private static DispatchImport Parse(IExcelDataReader reader)
        {
            if (!reader.Read())
                throw new InvalidDataException("配货单为空。");
            var headers = Enumerable.Range(0, reader.FieldCount)
                .Select(index => Cell(reader, index).TrimStart('\uFEFF')).ToArray();
            if (Required.Any(header => headers.Count(value => value == header) != 1)
                || headers.Count(value => value == "订单编号") > 1)
                throw new InvalidDataException("首行须各包含一列商品名称、门店名称、配货数量、箱号、绳色。");
            var productColumn = Array.IndexOf(headers, Required[0]);
            var storeColumn = Array.IndexOf(headers, Required[1]);
            var quantityColumn = Array.IndexOf(headers, Required[2]);
            var boxColumn = Array.IndexOf(headers, Required[3]);
            var ropeColumn = Array.IndexOf(headers, Required[4]);
            var orderColumn = Array.IndexOf(headers, "订单编号");
            var boxes = new List<PackingBox>();
            var byIdentity = new Dictionary<Tuple<string, string, string>, PackingBox>();
            var perBox = new Dictionary<PackingBox, Dictionary<Tuple<string, string>, PackingItem>>();
            PackingBox current = null;
            for (var line = 2; reader.Read(); line++)
            {
                if (line > 10001)
                    throw new InvalidDataException("最多支持 10,000 行配货明细。");
                var product = Cell(reader, productColumn);
                var store = Cell(reader, storeColumn);
                var quantity = Cell(reader, quantityColumn);
                var box = Cell(reader, boxColumn);
                var rope = Cell(reader, ropeColumn);
                var order = orderColumn < 0 ? "" : Cell(reader, orderColumn);
                if (product.Length + store.Length + quantity.Length + box.Length + rope.Length + order.Length == 0)
                {
                    current = null;
                    continue;
                }
                if (product.Length == 0 || store.Length == 0 || rope.Length == 0 || (orderColumn >= 0 && order.Length == 0)
                    || new[] { product, store, box, rope, order }.Any(value => value.Length > 200))
                    throw LineError(line, "商品、门店、绳色及已填写的订单编号列不能为空，字段最多 200 字符。");
                int count;
                if (!Int32.TryParse(quantity, NumberStyles.None, CultureInfo.InvariantCulture, out count)
                    || count < 1 || count > 999999)
                    throw LineError(line, "配货数量须为 1–999999 的整数。");
                if (box.Length > 0)
                {
                    var key = Tuple.Create(order, store, box);
                    PackingBox previous;
                    byIdentity.TryGetValue(key, out previous);
                    if (orderColumn >= 0 && previous != null)
                        current = previous;
                    else
                    {
                        current = new PackingBox
                        {
                            Order = order, Store = store, Number = box,
                            Occurrence = previous == null ? 1 : previous.Occurrence + 1
                        };
                        boxes.Add(current);
                        byIdentity[key] = current;
                        perBox.Add(current, new Dictionary<Tuple<string, string>, PackingItem>());
                    }
                }
                else if (current == null || current.Store != store || current.Order != order)
                    throw LineError(line, "箱号为空，且无法接续前一行的箱。");
                PackingItem item;
                var items = perBox[current];
                var itemKey = Tuple.Create(product, rope);
                if (!items.TryGetValue(itemKey, out item))
                {
                    item = new PackingItem { Product = product, SourceRope = rope };
                    items.Add(itemKey, item);
                    current.Items.Add(item);
                }
                if ((long)item.Target + count > Int32.MaxValue)
                    throw LineError(line, "合并后的规格数量超过上限。");
                item.Target += count;
            }
            if (boxes.Count == 0)
                throw new InvalidDataException("文件没有配货明细。");
            var digest = MakeDigest(boxes, orderColumn >= 0);
            if (orderColumn < 0)
                foreach (var box in boxes)
                    box.Order = "配货批次 " + digest.Substring(0, 12);
            return new DispatchImport { Boxes = boxes, Digest = digest, hasSourceOrders = orderColumn >= 0 };
        }

        private static string Cell(IExcelDataReader reader, int index)
        {
            if (index >= reader.FieldCount)
                return "";
            var value = reader.GetValue(index);
            if (value is double)
            {
                var number = (double)value;
                var format = reader.GetNumberFormatString(index);
                if (number >= 0 && number == Math.Truncate(number) && !String.IsNullOrEmpty(format)
                    && format.Length <= 32 && format.All(character => character == '0'))
                    return number.ToString(format, CultureInfo.InvariantCulture);
            }
            return Convert.ToString(value, CultureInfo.InvariantCulture).Trim();
        }

        private static InvalidDataException LineError(int line, string message)
        {
            return new InvalidDataException(String.Format("第 {0} 行：{1}", line, message));
        }

        private static string MakeDigest(List<PackingBox> boxes, bool hasOrder)
        {
            IEnumerable<PackingBox> normalized = boxes;
            if (hasOrder)
                normalized = boxes.OrderBy(box => box.Order, StringComparer.Ordinal)
                    .ThenBy(box => box.Store, StringComparer.Ordinal).ThenBy(box => box.Number, StringComparer.Ordinal);
            using (var bytes = new MemoryStream())
            using (var writer = new BinaryWriter(bytes, Encoding.UTF8))
            using (var sha = SHA256.Create())
            {
                writer.Write(hasOrder);
                foreach (var box in normalized)
                {
                    writer.Write(box.Order);
                    writer.Write(box.Store);
                    writer.Write(box.Number);
                    writer.Write(box.Occurrence);
                    writer.Write(box.Items.Count);
                    foreach (var item in box.Items.OrderBy(entry => entry.Product, StringComparer.Ordinal)
                        .ThenBy(entry => entry.SourceRope, StringComparer.Ordinal))
                    {
                        writer.Write(item.Product);
                        writer.Write(item.SourceRope);
                        writer.Write(item.Target);
                    }
                }
                writer.Flush();
                bytes.Position = 0;
                return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
            }
        }
    }
}
