
using System;
using System.Collections.Generic;
using System.Globalization;
using XRemoting;
using XRemoting.Data;
using XRemoting.Flow;

namespace SellaBridgeLoginTest
{
    public class BookViewer : IDisposable
    {
        private const int Levels = 5;

        private readonly InstrumentKey _instrument;
        private readonly object _sync = new object();

        private readonly BookLevel[] _bid = new BookLevel[Levels];
        private readonly BookLevel[] _ask = new BookLevel[Levels];

        private Subscription _subscription;
        private bool _inSnapshot;
        private bool _snapshotReady;
        private bool _disposed;
        private DateTime _lastUpdate;
        private bool _showOnConsole = true;

        public bool ShowOnConsole
        {
            get { return _showOnConsole; }
            set { _showOnConsole = value; }
        }

        public BookViewer(InstrumentKey instrument)
        {
            _instrument = instrument;

            for (int i = 0; i < Levels; i++)
            {
                _bid[i] = new BookLevel();
                _ask[i] = new BookLevel();
            }
        }

        public bool IsReady
        {
            get
            {
                lock (_sync)
                    return _snapshotReady;
            }
        }

        public void Start()
        {
            if (_subscription != null)
                throw new InvalidOperationException(
                    "Book già sottoscritto.");

            List<InstrumentKey> instruments =
                new List<InstrumentKey> { _instrument };

            _subscription = Session.SubscribeInfo(
                SubscriptionType.Book,
                SubscribeUpdateModes.SnapshotAndRefresh,
                Session.CreateAutoDispatchQueue(ReceiveMessage),
                instruments);
        }

        private void ReceiveMessage(Message message)
        {
            lock (_sync)
            {
                switch (message.MessageType)
                {
                    case MessageTypes.SnapshotStart:
                        _inSnapshot = true;
                        _snapshotReady = false;
                        ClearBook();
                        break;

                    case MessageTypes.SnapshotUpdate:
                        if (_inSnapshot)
                            UpdateBook(message);
                        break;

                    case MessageTypes.SnapshotEnd:
                        _inSnapshot = false;
                        _snapshotReady = true;
                        _lastUpdate = DateTime.Now;
                        if (ShowOnConsole)
                            Render();
                        break;

                    case MessageTypes.RefreshUpdate:
                        if (!_inSnapshot)
                        {
                            UpdateBook(message);
                            _lastUpdate = DateTime.Now;
                            if (ShowOnConsole)
                            Render();
                        }
                        break;
                }
            }
        }

        private void UpdateBook(Message message)
        {
            foreach (Field field in message.Fields)
            {
                if (field.Content == null)
                    continue;

                string name = field.Name;
                string value = Convert.ToString(
                    field.Content,
                    CultureInfo.InvariantCulture);

                int level;

                if (TryGetLevel(name, "BID_NUMBER_", out level))
                    _bid[level].SetNumber(value);

                else if (TryGetLevel(name, "BID_QTY_", out level))
                    _bid[level].SetQuantity(value);

                else if (TryGetLevel(name, "BID_PRICE_", out level))
                    _bid[level].SetPrice(value);

                else if (TryGetLevel(name, "ASK_NUMBER_", out level))
                    _ask[level].SetNumber(value);

                else if (TryGetLevel(name, "ASK_QTY_", out level))
                    _ask[level].SetQuantity(value);

                else if (TryGetLevel(name, "ASK_PRICE_", out level))
                    _ask[level].SetPrice(value);
            }
        }

        private bool TryGetLevel(
            string fieldName,
            string prefix,
            out int level)
        {
            level = -1;

            if (!fieldName.StartsWith(
                prefix,
                StringComparison.OrdinalIgnoreCase))
                return false;

            int parsed;

            if (!int.TryParse(
                fieldName.Substring(prefix.Length),
                out parsed))
                return false;

            if (parsed < 1 || parsed > Levels)
                return false;

            level = parsed - 1;
            return true;
        }

        private void ClearBook()
        {
            for (int i = 0; i < Levels; i++)
            {
                _bid[i].Clear();
                _ask[i].Clear();
            }
        }

        // Restituisce una copia coerente dei dati del Book.
        public BookSnapshot GetSnapshot()
        {
            lock (_sync)
            {
                if (!_snapshotReady)
                    return null;

                BookLevelSnapshot[] bids =
                    new BookLevelSnapshot[Levels];

                BookLevelSnapshot[] asks =
                    new BookLevelSnapshot[Levels];

                for (int i = 0; i < Levels; i++)
                {
                    bids[i] = _bid[i].ToSnapshot();
                    asks[i] = _ask[i].ToSnapshot();
                }

                return new BookSnapshot(
                    bids,
                    asks,
                    _lastUpdate);
            }
        }

        private void Render()
        {
            try
            {
                Console.SetCursorPosition(0, 0);
            }
            catch (Exception)
            {
                return;
            }

            WriteLine("==============================================================");
            WriteLine(" SELLA BOOK - " +
                _instrument.MarketCode + " / " +
                _instrument.StockCode);

            WriteLine("==============================================================");
            WriteLine(" LIV. |     BID ACQUISTI       |       ASK VENDITE");
            WriteLine("      | PROP.   QTA      PREZZO | PREZZO      QTA   PROP.");
            WriteLine("--------------------------------------------------------------");

            for (int i = 0; i < Levels; i++)
            {
                WriteLine(string.Format(
                    "  {0,2}  | {1,5} {2,9} {3,11} | {4,11} {5,9} {6,5}",
                    i + 1,
                    _bid[i].Number,
                    _bid[i].Quantity,
                    _bid[i].Price,
                    _ask[i].Price,
                    _ask[i].Quantity,
                    _ask[i].Number));
            }

            WriteLine("--------------------------------------------------------------");
            WriteLine(" Aggiornamento: " +
                _lastUpdate.ToString("HH:mm:ss.fff"));
            WriteLine(" Stato: RICEZIONE DATI");
            WriteLine("==============================================================");
            WriteLine(" Premi Q per uscire.");

            Console.Out.Flush();
        }

        private void WriteLine(string text)
        {
            Console.WriteLine(text.PadRight(78));
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;

            if (_subscription == null)
                return;

            try
            {
                Session.UnsubscribeInfo(_subscription);
            }
            finally
            {
                if (_subscription.Queue != null)
                    _subscription.Queue.Dispose();

                _subscription = null;
            }
        }
    }

    public class BookLevel
    {
        public string Number { get; private set; }
        public string Quantity { get; private set; }
        public string Price { get; private set; }

        public decimal? NumberValue { get; private set; }
        public decimal? QuantityValue { get; private set; }
        public decimal? PriceValue { get; private set; }

        public BookLevel()
        {
            Clear();
        }

        public void Clear()
        {
            Number = "-";
            Quantity = "-";
            Price = "-";

            NumberValue = null;
            QuantityValue = null;
            PriceValue = null;
        }

        public void SetNumber(string value)
        {
            Number = value;
            NumberValue = ParseDecimal(value);
        }

        public void SetQuantity(string value)
        {
            Quantity = value;
            QuantityValue = ParseDecimal(value);
        }

        public void SetPrice(string value)
        {
            Price = value;
            PriceValue = ParseDecimal(value);
        }

        private static decimal? ParseDecimal(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return null;

            string normalized = value.Trim();
            int comma = normalized.LastIndexOf(',');
            int dot = normalized.LastIndexOf('.');
            if (comma >= 0 && dot >= 0)
            {
                if (comma > dot) normalized = normalized.Replace(".", "").Replace(',', '.');
                else normalized = normalized.Replace(",", "");
            }
            else if (comma >= 0)
                normalized = normalized.Replace(',', '.');

            decimal result;
            if (decimal.TryParse(normalized, NumberStyles.Number, CultureInfo.InvariantCulture, out result))
                return result;

            return null;
        }

        public BookLevelSnapshot ToSnapshot()
        {
            return new BookLevelSnapshot(
                NumberValue,
                QuantityValue,
                PriceValue);
        }
    }

    public class BookLevelSnapshot
    {
        public decimal? Number { get; private set; }
        public decimal? Quantity { get; private set; }
        public decimal? Price { get; private set; }

        public BookLevelSnapshot(
            decimal? number,
            decimal? quantity,
            decimal? price)
        {
            Number = number;
            Quantity = quantity;
            Price = price;
        }
    }

    public class BookSnapshot
    {
        public BookLevelSnapshot[] Bids { get; private set; }
        public BookLevelSnapshot[] Asks { get; private set; }
        public DateTime Timestamp { get; private set; }

        public BookSnapshot(
            BookLevelSnapshot[] bids,
            BookLevelSnapshot[] asks,
            DateTime timestamp)
        {
            Bids = bids;
            Asks = asks;
            Timestamp = timestamp;
        }
    }
}
