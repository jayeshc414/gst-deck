using GstDeck.Samples;

// Writes the made-up sample files.  dotnet run --project tools/GstDeck.Samples -- samples
// A large Tally file for a speed check:  ... -- big big.xml 200000
if (args is ["big", var path, var count]) { BigTally.Write(path, int.Parse(count)); Console.WriteLine($"{path}: {new FileInfo(path).Length / 1048576} MB"); return; }
var dir = args.Length > 0 ? args[0] : "samples";
SampleSet.WriteAll(dir);
Console.WriteLine($"Samples written to {Path.GetFullPath(dir)}");
