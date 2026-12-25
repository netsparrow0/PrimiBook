using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using XRemoting;
using XRemoting.Data;
using XRemoting.Flow;

namespace TradingSystemVirtual
{
    public class InstrumentRecord
    {
        public string StockCode { get; set; }
        public string MarketCode { get; set; }
        public string PushCode { get; set; }
        public string Description { get; set; }
        public string IsinCode { get; set; }
        public int BookLevels { get; set; }
        public InstrumentKey ToInstrumentKey() { return new InstrumentKey(StockCode, MarketCode, PushCode); }
        public override string ToString() { return StockCode + " - " + Description; }
    }

    public class InstrumentLookup
    {
        private readonly List<InstrumentRecord> instruments = new List<InstrumentRecord>();
        private readonly object sync = new object();

        public InstrumentRecord Find(string input, int timeoutSeconds = 30)
        {
            if (string.IsNullOrWhiteSpace(input)) return null;
            input = input.Trim();
            int dotIndex = input.IndexOf('.');
            if (dotIndex > 0 && dotIndex < input.Length - 1)
            {
                string marketCode = input.Substring(0, dotIndex).Trim();
                string stockCode = input.Substring(dotIndex + 1).Trim();
                if (string.IsNullOrWhiteSpace(marketCode) || string.IsNullOrWhiteSpace(stockCode)) return null;
                return LoadSingleInstrument(marketCode, stockCode, timeoutSeconds);
            }
            return Search(input).FirstOrDefault();
        }

        public InstrumentRecord LoadSingleInstrument(string marketCode, string stockCode, int timeoutSeconds = 30)
        {
            if (!Session.LoggedIn) throw new InvalidOperationException("Sessione Bridge non autenticata.");
            if (string.IsNullOrWhiteSpace(marketCode) || string.IsNullOrWhiteSpace(stockCode)) return null;
            List<InstrumentKey> request = new List<InstrumentKey> { new InstrumentKey(stockCode, marketCode) };
            List<InstrumentRecord> result = LoadAnagraphy(request, timeoutSeconds);
            InstrumentRecord record = result.FirstOrDefault();
            if (record == null) return null;
            lock (sync)
            {
                InstrumentRecord existing = instruments.FirstOrDefault(x =>
                    string.Equals(x.StockCode, record.StockCode, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(x.MarketCode, record.MarketCode, StringComparison.OrdinalIgnoreCase));
                if (existing != null) instruments.Remove(existing);
                instruments.Add(record);
            }
            return record;
        }

        public bool LoadMarket(string marketCode, int timeoutSeconds = 30)
        {
            if (!Session.LoggedIn) throw new InvalidOperationException("Sessione Bridge non autenticata.");
            lock (sync) instruments.Clear();
            List<InstrumentKey> stocks = Session.GetInstruments(marketCode);
            if (stocks == null || stocks.Count == 0) return false;
            const int batchSize = 100;
            for (int start = 0; start < stocks.Count; start += batchSize)
            {
                List<InstrumentKey> batch = stocks.Skip(start).Take(batchSize).ToList();
                List<InstrumentRecord> records = LoadAnagraphy(batch, timeoutSeconds);
                lock (sync) instruments.AddRange(records);
                Console.WriteLine("Caricati " + Math.Min(start + batchSize, stocks.Count) + " / " + stocks.Count);
            }
            lock (sync) return instruments.Count > 0;
        }

        private static List<InstrumentRecord> LoadAnagraphy(List<InstrumentKey> request, int timeoutSeconds)
        {
            List<InstrumentRecord> result = new List<InstrumentRecord>();
            if (request == null || request.Count == 0) return result;
            using (ManualResetEventSlim completed = new ManualResetEventSlim(false))
            {
                Exception callbackError = null;
                Subscription subscription = null;
                try
                {
                    subscription = Session.SubscribeInfo(
                        SubscriptionType.Anagraphy,
                        SubscribeUpdateModes.SnapshotAndRefresh,
                        Session.CreateAutoDispatchQueue(message =>
                        {
                            try
                            {
                                if (message.MessageType == MessageTypes.SnapshotUpdate)
                                {
                                    InstrumentRecord record = ParseInstrument(message);
                                    if (record != null) lock (result) result.Add(record);
                                }
                                else if (message.MessageType == MessageTypes.SnapshotEnd) completed.Set();
                            }
                            catch (Exception ex) { callbackError = ex; completed.Set(); }
                        }), request);
                    if (!completed.Wait(TimeSpan.FromSeconds(timeoutSeconds)))
                        throw new TimeoutException("Timeout durante il caricamento dell'anagrafica.");
                    if (callbackError != null) throw new Exception("Errore durante la lettura anagrafica.", callbackError);
                }
                finally
                {
                    if (subscription != null)
                    {
                        try { Session.UnsubscribeInfo(subscription); }
                        finally { if (subscription.Queue != null) subscription.Queue.Dispose(); }
                    }
                }
            }
            return result;
        }

        public List<InstrumentRecord> Search(string pattern)
        {
            if (string.IsNullOrWhiteSpace(pattern)) pattern = "*";
            if (!pattern.Contains("*") && !pattern.Contains("?")) pattern = "*" + pattern + "*";
            string regexPattern = "^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$";
            Regex regex = new Regex(regexPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            lock (sync)
                return instruments.Where(x => regex.IsMatch(x.Description ?? "") || regex.IsMatch(x.StockCode ?? ""))
                    .OrderBy(x => x.Description).ToList();
        }

        private static InstrumentRecord ParseInstrument(Message message)
        {
            Dictionary<string, string> fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (Field field in message.Fields)
                fields[field.Name] = field.Content == null ? null : field.Content.ToString();
            string stockCode = GetField(fields, "StockCode");
            string marketCode = GetField(fields, "MarketCode");
            string pushCode = GetField(fields, "PushCode");
            if (string.IsNullOrWhiteSpace(stockCode) || string.IsNullOrWhiteSpace(marketCode) || string.IsNullOrWhiteSpace(pushCode)) return null;
            int bookLevels = 0;
            int.TryParse(GetField(fields, "BookLevels"), out bookLevels);
            return new InstrumentRecord { StockCode = stockCode, MarketCode = marketCode, PushCode = pushCode,
                Description = GetField(fields, "Description"), IsinCode = GetField(fields, "ISIN_CODE"), BookLevels = bookLevels };
        }

        private static string GetField(Dictionary<string, string> fields, string name)
        {
            string value;
            return fields.TryGetValue(name, out value) ? value : null;
        }
    }
}
