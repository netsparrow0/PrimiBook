




using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using XRemoting;
using XRemoting.Data;
using XRemoting.Flow;

namespace TradingSystemMonitor
{
    public class OrderMonitor : IDisposable
    {
        private readonly object sync = new object();
        private readonly string targetOrderCode;

        private Subscription subscription;
        private OrderData currentOrder;

        private int lastPriority = int.MinValue;
        private bool inSnapshot;
        private bool snapshotCompleted;
        private bool disposed;
        private int receivedMessages;
        private int messagesAfterSnapshot;

        public int ReceivedMessages => Volatile.Read(ref receivedMessages);
        public int MessagesAfterSnapshot => Volatile.Read(ref messagesAfterSnapshot);

        public event Action<OrderData> OrderUpdated;
        public event Action<string> Information;
        public event Action<string> Error;
        public event Action<string> Diagnostic;

        public OrderData CurrentOrder
        {
            get
            {
                lock (sync)
                    return currentOrder == null ? null : currentOrder.Clone();
            }
        }

        public bool SnapshotCompleted
        {
            get
            {
                lock (sync)
                    return snapshotCompleted;
            }
        }

        public OrderMonitor(string orderCode)
        {
            if (string.IsNullOrWhiteSpace(orderCode))
                throw new ArgumentException("Codice ordine non valido.");

            targetOrderCode = orderCode.Trim();
        }

        public void Start()
        {
            if (subscription != null)
                throw new InvalidOperationException(
                    "OrderMonitor già avviato.");

            OrdersFilter filter = new OrdersFilter();
            // Test diagnostico: nessun filtro temporale su DateFrom.

            subscription = Session.SubscribeInfo(
                SubscriptionType.OrderStatus,
                SubscribeUpdateModes.SnapshotAndRefresh,
                Session.CreateAutoDispatchQueue(ReceiveMessage),
                filter);

            Information?.Invoke(
                "Sottoscrizione OrderStatus avviata. Ordine richiesto: " +
                targetOrderCode);
        }

        private void ReceiveMessage(Message message)
        {
            try
            {
                int number = Interlocked.Increment(ref receivedMessages);
                bool afterSnapshot;
                lock (sync)
                    afterSnapshot = snapshotCompleted;
                if (afterSnapshot)
                    Interlocked.Increment(ref messagesAfterSnapshot);

                // Log di ingresso prima di elaborare i campi.
                Diagnostic?.Invoke($"[RX #{number}] {DateTime.Now:HH:mm:ss.fff} " +
                    $"MessageType={message.MessageType}; dopoSnapshot={afterSnapshot}");

                List<string> receivedFields = new List<string>();
                foreach (Field field in message.Fields)
                {
                    if (field == null || string.IsNullOrWhiteSpace(field.Name))
                        continue;
                    // Valori grezzi per distinguere refresh parziali e chiavi mancanti.
                    receivedFields.Add(message.MessageType == MessageTypes.RefreshUpdate
                        ? field.Name + "=" + (field.Content == null ? "(null)" : field.Content.ToString())
                        : field.Name);
                }
                Diagnostic?.Invoke($"[RX #{number}] Fields=" +
                    (receivedFields.Count == 0 ? "(nessuno)" : string.Join(", ", receivedFields)));

                switch (message.MessageType)
                {
                    case MessageTypes.SnapshotStart:
                        lock (sync)
                        {
                            inSnapshot = true;
                            snapshotCompleted = false;
                            currentOrder = null;
                            lastPriority = int.MinValue;
                        }
                        break;

                    case MessageTypes.SnapshotUpdate:
                        if (inSnapshot)
                            ProcessOrderMessage(message);
                        break;

                    case MessageTypes.SnapshotEnd:
                        bool found;

                        lock (sync)
                        {
                            inSnapshot = false;
                            snapshotCompleted = true;
                            found = currentOrder != null;
                        }

                        if (found)
                            Information?.Invoke(
                                "Snapshot completato: ordine trovato.");
                        else
                            Information?.Invoke(
                                "Snapshot completato: ordine non trovato.");

                        break;

                    case MessageTypes.RefreshUpdate:
                        if (!inSnapshot)
                        {
                            Diagnostic?.Invoke("[RX] Refresh: inizio elaborazione.");
                            ProcessOrderMessage(message);
                            Diagnostic?.Invoke("[RX] Refresh: fine elaborazione.");
                        }
                        else
                            Diagnostic?.Invoke("[RX] Refresh ignorato durante snapshot.");
                        break;

                    default:
                        Diagnostic?.Invoke(
                            "[RX] Tipo messaggio non gestito: " +
                            message.MessageType);
                        break;
                }
            }
            catch (Exception ex)
            {
                Error?.Invoke(
                    "Errore durante la lettura OrderStatus: " +
                    ex);
            }
        }
        private void ProcessOrderMessage(Message message)
        {
            Dictionary<string, string> fields =
                new Dictionary<string, string>(
                    StringComparer.OrdinalIgnoreCase);

            foreach (Field field in message.Fields)
            {
                if (field.Content == null)
                    continue;

                fields[field.Name] = field.Content.ToString();
            }

            string receivedCode = Get(fields, "V_ORDER_CODE");

            // Per identificare la riga deve essere presente il codice ordine.
            // Non associamo mai un aggiornamento privo di chiave a un altro ordine.
            if (string.IsNullOrWhiteSpace(receivedCode))
            {
                // Diagnostica: alcuni refresh possono essere parziali e non contenere
                // la chiave dell'ordine. Non li associamo automaticamente al target.
                string fieldNames = string.Join(", ", fields.Keys);
                Diagnostic?.Invoke("Refresh OrderStatus senza V_ORDER_CODE. Campi ricevuti: " +
                    (string.IsNullOrWhiteSpace(fieldNames) ? "(nessuno)" : fieldNames));
                return;
            }

            if (!string.Equals(
                receivedCode.Trim(),
                targetOrderCode,
                StringComparison.OrdinalIgnoreCase))
                return;

            OrderData updated;

            lock (sync)
            {
                if (currentOrder == null)
                    currentOrder = new OrderData();

                int priority;
                string priorityText = Get(fields, "N_STATUS_PRIORITY");

                if (!string.IsNullOrWhiteSpace(priorityText) &&
                    int.TryParse(priorityText, out priority))
                {
                    if (priority < lastPriority)
                        return;

                    lastPriority = priority;
                    currentOrder.StatusPriority = priority;
                }

                ApplyFields(currentOrder, fields);
                updated = currentOrder.Clone();
            }

            OrderUpdated?.Invoke(updated);
        }

        private static void ApplyFields(
            OrderData order,
            Dictionary<string, string> fields)
        {
            string value;

            value = Get(fields, "V_ORDER_CODE");
            if (value != null)
                order.OrderCode = value;

            value = Get(fields, "V_STATUS");
            if (value != null)
                order.Status = value;

            value = Get(fields, "V_OPERATION_TYPE");
            if (value != null)
                order.OperationType = value;

            value = Get(fields, "V_ORDER_TYPE");
            if (value != null)
                order.OrderType = value;

            value = Get(fields, "V_MARKET_CODE");
            if (value != null)
                order.MarketCode = value;

            value = Get(fields, "V_PRODUCT_CODE");
            if (value != null)
                order.InstrumentCode = value;

            value = Get(fields, "N_PRICE_LIMIT");
            if (value != null)
                order.PriceLimit = ParseDecimal(value);

            value = Get(fields, "N_QTY");
            if (value != null)
                order.Quantity = ParseDecimal(value);

            value = Get(fields, "N_TOTAL_EXECUTED_QTY");
            if (value != null)
                order.ExecutedQuantity = ParseDecimal(value);

            value = Get(fields, "N_MEDIAN_EXECUTED_PRICE");
            if (value != null)
                order.AverageExecutedPrice = ParseDecimal(value);

            value = Get(fields, "V_VALID_DATE");
            if (value != null)
                order.ValidDate = value;

            value = Get(fields, "F_CAN_BE_MODIFIED");
            if (value != null)
                order.CanBeModified = value == "1";

            value = Get(fields, "F_CAN_BE_DELETED");
            if (value != null)
                order.CanBeDeleted = value == "1";
        }

        private static string Get(
            Dictionary<string, string> fields,
            string name)
        {
            string value;
            return fields.TryGetValue(name, out value)
                ? value
                : null;
        }

        private static decimal ParseDecimal(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return 0m;

            value = value.Trim();

            // Il Bridge può serializzare i decimali con virgola (es. 100,387)
            // oppure con punto (es. 100.387). Se sono presenti entrambi,
            // l'ultimo separatore viene considerato quello decimale.
            int comma = value.LastIndexOf(',');
            int dot = value.LastIndexOf('.');
            string normalized;

            if (comma >= 0 && dot >= 0)
            {
                if (comma > dot)
                    normalized = value.Replace(".", "").Replace(',', '.');
                else
                    normalized = value.Replace(",", "");
            }
            else if (comma >= 0)
            {
                normalized = value.Replace(',', '.');
            }
            else
            {
                normalized = value;
            }

            decimal result;
            if (decimal.TryParse(
                normalized,
                NumberStyles.Number,
                CultureInfo.InvariantCulture,
                out result))
                return result;

            throw new FormatException(
                "Valore numerico Bridge non riconosciuto: '" + value + "'.");
        }

        public void Dispose()
        {
            if (disposed)
                return;

            disposed = true;

            if (subscription == null)
                return;

            try
            {
                Session.UnsubscribeInfo(subscription);
            }
            finally
            {
                if (subscription.Queue != null)
                    subscription.Queue.Dispose();

                subscription = null;
            }
        }
    }
}



