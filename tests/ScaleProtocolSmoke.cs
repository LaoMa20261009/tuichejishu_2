using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using TuichePacking;

// Compile with PackingConsole/ScaleConnection.cs, PackingConsole/ScaleReading.cs and PackingConsole/Os2Sdk.cs.
internal static class ScaleProtocolSmoke
{
    private static void Check(bool condition, string scenario)
    {
        if (!condition)
            throw new InvalidOperationException(scenario);
    }

    private static byte[] Hex(string value)
    {
        return Enumerable.Range(0, value.Length / 2).Select(i => Convert.ToByte(value.Substring(2 * i, 2), 16)).ToArray();
    }

    private static List<ScaleSample> Feed(ScaleFrameDecoder decoder, byte[] bytes)
    {
        return decoder.Read(bytes, bytes.Length);
    }

    private static void CheckAutomaticPacking()
    {
        var packing = new AutomaticPacking();
        var start = DateTime.UtcNow;
        Func<int, decimal, bool?, decimal?> observe = (ms, grams, stable) =>
            packing.Observe(new ScaleSample { Grams = grams, Stable = stable }, start.AddMilliseconds(ms), 0.05m, 150m);

        Check(observe(0, 100, true) == null && !packing.HasReference, "automatic mode waits for a baseline");
        Check(observe(700, 100, true) == null && packing.HasReference, "initial weight is only a reference");
        Check(observe(900, 104, true) == null, "several grams of drift do not count");
        Check(observe(1000, 415, true) == null, "one frame cannot register a change");
        Check(observe(1300, 280, false) == null, "unstable frame interrupts the settling period");
        Check(observe(1450, 416, true) == null && observe(2150, 417, true) == 317,
            "stable total weight difference tolerates a few grams of variation");
        packing.Commit(417m);
        Check(observe(2450, 418, true) == null, "held weight does not count again");
        Check(observe(2700, 247, true) == null && observe(3400, 247, true) == -170, "stable removal is negative");
        Check(observe(3650, 247, true) == null, "failed recording is not retried on the same reading");
        Check(observe(5450, 800, true) == null && !packing.HasReference, "sample timeout discards the old reference");
        Check(observe(6150, 801, true) == null && packing.HasReference, "resumed signal establishes a new reference");
    }

    private static void Main()
    {
        var decoder = new ScaleFrameDecoder();
        var cas = Hex("0102532030312e3233346b67650304");
        for (int i = 0; i < cas.Length - 2; i++)
            Check(Feed(decoder, new[] { cas[i] }).Count == 0, "partial CAS frame");
        var received = Feed(decoder, cas.Skip(cas.Length - 2).ToArray()).Single();
        Check(received.Format == ScaleFormat.Cas && received.Grams == 1234 && received.Stable == true, "CAS kilograms");

        var active = Hex("025320203132332e3420673e0310");
        Check(Feed(decoder, active).Single().Grams == 123.4m, "active CAS with no SOH and a status byte");

        var unstable = Hex("0201552d30302e3131356b676f0304");
        received = Feed(decoder, unstable).Single();
        Check(received.Grams == -115 && received.Stable == false, "CAS other prefix and negative weight");
        var badCas = (byte[])cas.Clone();
        badCas[12] ^= 1;
        Check(Feed(new ScaleFrameDecoder(), badCas.Concat(cas).ToArray()).Single().Grams == 1234, "CAS checksum and resync");

        var fault = Feed(decoder, Hex("010246202d2d2d2d2d2d6b676a0304")).Single();
        Check(!fault.Grams.HasValue && !String.IsNullOrEmpty(fault.Fault), "fault is not a weight");
        var reading = new ScaleReading();
        reading.Report(received, DateTime.UtcNow);
        Check(reading.HasWeight && !reading.Stable, "hardware unstable flag");
        reading.Report(fault, DateTime.UtcNow);
        Check(reading.Online && !reading.HasWeight && !reading.Stable, "fault invalidates previous measured weight");

        // V1.032 signed-magnitude examples, with the SDK's CRC-16/XMODEM and high-byte-first checksum.
        var digit = Hex("ab00000000800200000000083501000103800004d21662");
        decoder = new ScaleFrameDecoder();
        Check(Feed(decoder, digit.Take(14).ToArray()).Count == 0, "partial binary payload");
        var binary = Feed(decoder, digit.Skip(14).ToArray()).Single();
        Check(binary.Format == ScaleFormat.DigitOpBox && binary.Grams == -1234 && binary.Stable == true, "DigitOpBox kilograms");
        var bad = digit.ToArray();
        bad[bad.Length - 1] ^= 1;
        Check(Feed(new ScaleFrameDecoder(), bad.Concat(digit).ToArray()).Single().Grams == -1234, "CRC check and resync");
        var push = Hex("ab00000000830000000000083600000000000004d227fb");
        Check(Feed(decoder, push).Single().Grams == 1234, "DigitOpBox active grams");
        reading.Report(binary, DateTime.UtcNow);
        Check(reading.HasWeight && reading.Stable && reading.Value == -1234, "device stable reading replaces fault");

        var text = Feed(new ScaleFrameDecoder(), Encoding.ASCII.GetBytes("123.45 g\r\n")).Single();
        Check(text.Format == ScaleFormat.PlainText && text.Grams == 123.45m && !text.Stable.HasValue, "legacy text");
        var start = DateTime.UtcNow;
        var polling = new ScalePolling(start);
        var none = new List<ScaleSample>();
        Check(polling.Next(start, none, false) == null, "listen for unsolicited data");
        Check(polling.Next(start.AddMilliseconds(350), none, false).SequenceEqual(Hex("11")), "SDK passive request");
        Check(polling.Next(start.AddMilliseconds(850), none, false).SequenceEqual(Hex("05")), "CAS handshake");
        Check(polling.Next(start.AddMilliseconds(880), none, true).SequenceEqual(Hex("11")), "request after ACK");
        Check(polling.Next(start.AddMilliseconds(1320), none, false).SequenceEqual(Hex("ab00000000800200000000002d")), "binary read command");

        polling = new ScalePolling(start);
        Check(polling.Next(start.AddMilliseconds(100), new List<ScaleSample> { binary }, false) == null, "streaming frame suppresses poll");
        Check(polling.Next(start.AddMilliseconds(350), none, false).SequenceEqual(Hex("ab00000000800200000000002d")), "binary polling");
        var activeOnly = new ScalePolling(start, ScaleMode.CasActive);
        Check(activeOnly.Next(start.AddSeconds(10), none, false) == null, "CAS active mode does not send prompts");
        var casOnly = new ScalePolling(start, ScaleMode.CasPassive);
        Check(casOnly.Next(start.AddMilliseconds(350), none, false).SequenceEqual(Hex("11")), "CAS passive starts with DC1");
        Check(casOnly.Next(start.AddMilliseconds(850), none, false).SequenceEqual(Hex("05")), "CAS passive tries ENQ");
        Check(casOnly.Next(start.AddMilliseconds(1350), none, false).SequenceEqual(Hex("11")), "CAS passive does not send binary requests");
        var digitOnly = new ScalePolling(start, ScaleMode.DigitOpBox);
        Check(digitOnly.Next(start.AddMilliseconds(350), none, false).SequenceEqual(Hex("ab00000000800200000000002d")),
            "DigitOpBox mode reads immediately with its own command");

        var sdkCas = Os2Sdk.FromCas("S", "+", "3.45", "kg");
        Check(sdkCas.Stable == true && sdkCas.Grams == 3450 && ScaleSample.FormatGrams(sdkCas.Grams.Value) == "3450 克",
            "SDK CAS kilograms shown as whole grams");
        Check(Os2Sdk.FromCas("U", "-", "3.45", "g").Grams == -3.45m, "SDK CAS sign and grams");
        Check(!Os2Sdk.FromCas("F", "", "", "").Grams.HasValue, "SDK CAS fault");
        Check(Os2Sdk.FromSensor(2.45, 1, 1).Grams == 2450, "SDK DigitOpBox kilograms");
        Check(!Os2Sdk.FromSensor(2.45, 1, 3).Grams.HasValue, "SDK DigitOpBox fault");

        CheckAutomaticPacking();
        Console.WriteLine("OS2 serial frames, SDK sample conversion, polling and automatic packing passed.");
    }
}
