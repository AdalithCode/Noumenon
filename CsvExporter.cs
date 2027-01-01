using Noumenon.DutyTracking;
using System.Globalization;
using System.Text;

namespace Noumenon
{
    public static class CsvExporter
    {
        public static void Export(IEnumerable<DutyRecord> records, string filePath)
        {
            ExportSnapshot(Capture(records), filePath);
        }

        internal sealed record Row(DateTime Timestamp, string DutyName, string DutyType,
            bool JoinedInProgress, int WipeCount, int LalafellCount, string PlayerJob,
            TimeSpan TimeInDuty, bool Completed, (string Name, string Job, string Race)[] Party);

        internal static Row[] CaptureAnonymous(IEnumerable<DutyRecord> records, PlayerAnonymizer anonymizer,
            bool useJobs, Dictionary<uint, string> duties, string[] races)
        {
            // Edited text can contain identifying information. Only export trusted labels.
            var names = new HashSet<string>(duties.Values, StringComparer.OrdinalIgnoreCase);
            var types = DutyClassification.SupportedTypes.Select(type => type.Name)
                .Concat(["Alliance Raids", "Savage Raids", "Extreme Trials", "Unreal Trials"])
                .ToHashSet(StringComparer.Ordinal);
            var jobs = JobCatalog.Roles.SelectMany(role => role.Options).ToHashSet(StringComparer.OrdinalIgnoreCase);
            string Job(string job) => jobs.TryGetValue(job, out var known) ? known : "Unknown";

            return records.Select(record =>
            {
                if (!duties.TryGetValue(record.ContentFinderConditionId ?? 0, out var name) &&
                    !names.TryGetValue(record.DutyName, out name))
                    name = "Custom duty";
                var type = DutyClassification.DutyType(record);
                return new Row(record.Timestamp, name, types.Contains(type) ? type : "Unknown",
                    record.JoinedInProgress, record.WipeCount, record.LalafellCount, Job(record.PlayerJob),
                    record.TimeInDuty, record.Completed, record.Party.Select(player =>
                    {
                        var job = Job(player.Job);
                        var label = anonymizer.Name(player.Name, player.World, useJobs, job);
                        var race = !string.IsNullOrEmpty(player.Race) && races.Contains(player.Race) ? player.Race : "Unknown";
                        return (label, job, race);
                    }).ToArray());
            }).ToArray();
        }

        internal static Row[] Capture(IEnumerable<DutyRecord> records) => records.Select(record => new Row(
            record.Timestamp, record.DutyName, DutyClassification.DutyType(record), record.JoinedInProgress,
            record.WipeCount, record.LalafellCount, record.PlayerJob, record.TimeInDuty,
            record.Completed, record.Party.Select(player => (player.Name, player.Job, player.Race)).ToArray())).ToArray();

        internal static void ExportSnapshot(IEnumerable<Row> records, string filePath)
        {
            var destination = Path.GetFullPath(filePath);
            var temporaryPath = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(stream, Encoding.UTF8))
                {
                    writer.WriteLine("Timestamp,DutyName,DutyType,JoinedInProgress,WipeCount,LalafellCount,PlayerJob,TimeInDuty,Completed,Party");
                    foreach (var record in records)
                    {
                        var partySummary = string.Join(" | ", record.Party.Select(player => $"{player.Name} ({player.Job}, {player.Race})"));
                        writer.WriteLine(string.Join(",",
                            record.Timestamp.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                            Escape(record.DutyName),
                            Escape(record.DutyType),
                            record.JoinedInProgress,
                            record.WipeCount.ToString(CultureInfo.InvariantCulture),
                            record.LalafellCount.ToString(CultureInfo.InvariantCulture),
                            Escape(record.PlayerJob),
                            Escape(record.TimeInDuty.ToString("c", CultureInfo.InvariantCulture)),
                            record.Completed,
                            Escape(partySummary)));
                    }
                    writer.Flush();
                    stream.Flush(flushToDisk: true);
                }
                File.Move(temporaryPath, destination, overwrite: true);
            }
            finally
            {
                try { File.Delete(temporaryPath); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private static string Escape(string value)
        {
            if (value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
            {
                return "\"" + value.Replace("\"", "\"\"") + "\"";
            }

            return value;
        }
    }
}
