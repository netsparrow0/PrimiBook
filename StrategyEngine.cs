using System;
using System.Collections.Generic;
using System.Globalization;
using SellaBridgeLoginTest;
using TradingSystemMonitor;

namespace TradingSystemVirtual.Strategy
{
    /// <summary>
    /// Porting della logica decisionale di TradingSystemPrimiBook.
    /// Non invia modifiche al Bridge: produce una proposta validata.
    /// </summary>
    public sealed class StrategyEngine
    {
        private const decimal Epsilon = 0.00001m;
        private const int TimeoutModifySeconds = 3;
        private const int MaxModifyRetries = 2;

        private readonly object sync = new object();
        private readonly string orderCode;
        private readonly string expectedInstrumentCode;
        private readonly StrategySettings settings;
        private readonly Action<string> log;

        private OrderData order;
        private BookSnapshot lastBook;

        private readonly decimal[] bidPrice = new decimal[5];
        private readonly decimal[] askPrice = new decimal[5];
        private readonly decimal[] bidQty = new decimal[5];
        private readonly decimal[] askQty = new decimal[5];
        private bool bookCacheInitialized;

        private decimal realPrice;
        private decimal requestedPrice;
        private decimal lastCheckedPrice;
        private decimal myOrderQty;
        private decimal realRemainQty;
        private string mySide = "";
        private string myStatus = "";
        private string modReason = "";

        // Modifying indica una richiesta effettivamente inviata al Bridge.
        // In questa versione rimane false perché l'invio è volutamente scollegato.
        private bool modifying;
        private bool proposalReady;
        private int modRetries;
        private int modifySecondCount;

        public event Action<decimal, string> ModificationProposed;

        public decimal RequestedPrice { get { lock (sync) return requestedPrice; } }
        public bool HasProposal { get { lock (sync) return proposalReady; } }
        public bool IsModificationInFlight { get { lock (sync) return modifying; } }
        public string ModificationReason { get { lock (sync) return modReason; } }

        public StrategyEngine(
            string orderCode,
            string expectedInstrumentCode,
            StrategySettings settings,
            Action<string> logger)
        {
            if (string.IsNullOrWhiteSpace(orderCode))
                throw new ArgumentException("Codice ordine obbligatorio.", "orderCode");
            if (settings == null)
                throw new ArgumentNullException("settings");

            this.orderCode = orderCode.Trim();
            this.expectedInstrumentCode = expectedInstrumentCode ?? "";
            this.settings = settings;
            this.log = logger ?? delegate { };
        }

        public void OnOrderUpdated(OrderData updated)
        {
            if (updated == null) return;
            if (!string.Equals(updated.OrderCode, orderCode, StringComparison.OrdinalIgnoreCase))
                return;

            lock (sync)
            {
                decimal previousPrice = realPrice;
                bool hadOrder = order != null;

                order = updated.Clone();
                realPrice = order.PriceLimit;
                myOrderQty = order.Quantity;
                realRemainQty = order.RemainingQuantity;
                mySide = order.Side;
                myStatus = order.Status;

                bool priceChanged = hadOrder &&
                    Math.Abs(realPrice - lastCheckedPrice) > Epsilon;
                lastCheckedPrice = realPrice;

                if (modifying)
                {
                    if (Math.Abs(realPrice - requestedPrice) < Epsilon)
                    {
                        log("MOD CONFERMATA: OrderStatus allineato a " + F(realPrice));
                        modifying = false;
                        proposalReady = false;
                        modRetries = 0;
                        modifySecondCount = 0;
                        modReason = "";
                    }
                    else
                    {
                        log("MOD IN ATTESA: Exchange a " + F(realPrice) +
                            ", richiesto " + F(requestedPrice));
                    }
                }
                else if (priceChanged && IsOrderActive())
                {
                    log("ORDER STATUS: cambio prezzo rilevato " +
                        F(previousPrice) + " -> " + F(realPrice) +
                        ". Rivaluto la posizione.");
                    EvaluateCurrentPosition();
                }
            }
        }

        public void OnBookUpdated(BookSnapshot snapshot)
        {
            if (snapshot == null) return;

            lock (sync)
            {
                lastBook = snapshot;
                bool changed = BookIsChanged(snapshot);
                bool myPriceChanged = Math.Abs(realPrice - lastCheckedPrice) > Epsilon;

                if (!changed && !myPriceChanged) return;
                lastCheckedPrice = realPrice;

                if (modifying) return;
                EvaluateCurrentPosition();
            }
        }

        /// <summary>
        /// Chiamare una volta al secondo, come l'evento Time originale.
        /// Il timeout viene attivato solo dopo che una richiesta è stata davvero inviata.
        /// </summary>
        public void OnTimer()
        {
            lock (sync)
            {
                if (!modifying) return;

                modifySecondCount++;
                if (modifySecondCount < TimeoutModifySeconds) return;

                log("TIMEOUT MOD: nessun OrderStatus dopo " +
                    TimeoutModifySeconds + " secondi.");

                if (modRetries < MaxModifyRetries)
                {
                    log("TIMEOUT: rivalutazione richiesta (retry " +
                        (modRetries + 1) + ").");
                    modifying = false;
                    EvaluateCurrentPosition();
                }
                else
                {
                    log("TIMEOUT: superato numero massimo retry; reset stato.");
                    modifying = false;
                    modRetries = 0;
                    modReason = "";
                    proposalReady = false;
                }
            }
        }

        /// <summary>
        /// Da chiamare soltanto nel punto in cui verrà collegata la chiamata Bridge.
        /// Consente alla macchina a stati di attendere l'OrderStatus e gestire timeout.
        /// </summary>
        public void MarkModificationSubmitted()
        {
            lock (sync)
            {
                if (!proposalReady)
                    throw new InvalidOperationException("Non esiste una proposta validata.");

                modifying = true;
                proposalReady = false;
                modRetries++;
                modifySecondCount = 0;
            }
        }

        public void ClearProposal()
        {
            lock (sync)
            {
                proposalReady = false;
                requestedPrice = 0m;
            }
        }

        private void EvaluateCurrentPosition()
        {
            if (!IsOrderActive()) return;
            if (lastBook == null) return;

            if (mySide == "Buy" && PriceAt(lastBook.Bids, 0) == 0m) return;
            if (mySide == "Sell" && PriceAt(lastBook.Asks, 0) == 0m) return;

            int pos = GetPosition(mySide, realPrice);
            if (pos < 0) return;

            decimal targetPrice = CalculateTargetPrice(mySide, pos);
            if (targetPrice <= 0m) return;

            if (Math.Abs(realPrice - targetPrice) > Epsilon)
            {
                log("Target (" + F(targetPrice) + ") diverso dal prezzo reale (" +
                    F(realPrice) + "). Valuto modifica.");
                ModifyOrder(targetPrice);
            }
        }

        private decimal CalculateTargetPrice(string side, int pos)
        {
            decimal sizeAhead = GetSizeAhead(side, pos);

            if (sizeAhead < settings.MaxSizeAhead)
            {
                modReason = "Maintain";
                return side == "Buy"
                    ? GetMaintainPriceBuy(pos)
                    : GetMaintainPriceSell(pos);
            }

            modReason = "Climb";
            return side == "Buy"
                ? GetClimbPriceBuy(pos)
                : GetClimbPriceSell(pos);
        }

        private bool BookIsChanged(BookSnapshot snapshot)
        {
            bool changed = false;
            int levels = Math.Min(5, Math.Min(snapshot.Bids.Length, snapshot.Asks.Length));

            for (int i = 0; i < levels; i++)
            {
                decimal bp = PriceAt(snapshot.Bids, i);
                decimal ap = PriceAt(snapshot.Asks, i);
                decimal bq = QuantityAt(snapshot.Bids, i);
                decimal aq = QuantityAt(snapshot.Asks, i);

                if (!bookCacheInitialized ||
                    Math.Abs(bidPrice[i] - bp) > Epsilon)
                {
                    bidPrice[i] = bp;
                    changed = true;
                }
                if (!bookCacheInitialized ||
                    Math.Abs(askPrice[i] - ap) > Epsilon)
                {
                    askPrice[i] = ap;
                    changed = true;
                }
                if (!bookCacheInitialized || bidQty[i] != bq)
                {
                    bidQty[i] = bq;
                    changed = true;
                }
                if (!bookCacheInitialized || askQty[i] != aq)
                {
                    askQty[i] = aq;
                    changed = true;
                }
            }

            bookCacheInitialized = true;
            return changed;
        }

        private int GetPosition(string side, decimal price)
        {
            BookLevelSnapshot[] levels = side == "Buy"
                ? lastBook.Bids : lastBook.Asks;

            for (int i = 0; i < levels.Length; i++)
            {
                if (Math.Abs(PriceAt(levels, i) - price) < Epsilon)
                    return i;
            }
            return -1;
        }

        private decimal GetSizeAhead(string side, int pos)
        {
            decimal size = 0m;
            BookLevelSnapshot[] levels = side == "Buy"
                ? lastBook.Bids : lastBook.Asks;

            for (int i = 0; i <= pos && i < levels.Length; i++)
            {
                decimal qty = QuantityAt(levels, i);
                if (qty <= 0m) continue;

                if (i == pos)
                {
                    qty -= realRemainQty;
                    if (qty <= 0m) continue;
                }

                decimal price = PriceAt(levels, i);
                if (price == 0m) continue;

                decimal newPrice = side == "Buy"
                    ? price + settings.Tick : price - settings.Tick;

                if (side == "Buy" && newPrice > settings.LimitBidAsk) continue;
                if (side == "Sell" && newPrice < settings.LimitBidAsk) continue;

                size += qty;
            }
            return size;
        }

        private List<decimal> GetEffectiveLevels(bool buy, int pos)
        {
            List<decimal> effective = new List<decimal>();
            decimal cumulative = 0m;
            BookLevelSnapshot[] levels = buy ? lastBook.Bids : lastBook.Asks;

            for (int i = 0; i < levels.Length; i++)
            {
                decimal qty = QuantityAt(levels, i);
                decimal basePrice = PriceAt(levels, i);
                if (qty <= 0m || basePrice == 0m) continue;

                decimal newPrice = buy
                    ? basePrice + settings.Tick
                    : basePrice - settings.Tick;

                if (buy && newPrice > settings.LimitBidAsk) continue;
                if (!buy && newPrice < settings.LimitBidAsk) continue;

                if (i == pos)
                {
                    qty -= realRemainQty;
                    if (qty <= 0m) continue;
                }

                cumulative += qty;
                if (cumulative < settings.MaxSizeAhead) continue;

                effective.Add(basePrice);
                if (effective.Count == 2) break;
            }
            return effective;
        }

        private decimal GetMaintainPriceBuy(int pos)
        {
            List<decimal> levels = GetEffectiveLevels(true, pos);
            if (levels.Count < 1) return 0m;

            decimal desired = levels[0] + settings.Tick;
            if (levels.Count > 1 && Math.Abs(desired - levels[1]) < Epsilon)
                desired += settings.Tick;

            decimal bestAsk = PriceAt(lastBook.Asks, 0);
            if (bestAsk > 0m && desired >= bestAsk) return 0m;
            return desired;
        }

        private decimal GetMaintainPriceSell(int pos)
        {
            List<decimal> levels = GetEffectiveLevels(false, pos);
            if (levels.Count < 1) return 0m;

            decimal desired = levels[0] - settings.Tick;
            if (levels.Count > 1 && Math.Abs(desired - levels[1]) < Epsilon)
                desired -= settings.Tick;

            decimal bestBid = PriceAt(lastBook.Bids, 0);
            if (bestBid > 0m && desired <= bestBid) return 0m;
            return desired;
        }

        private decimal GetClimbPriceBuy(int pos)
        {
            List<decimal> levels = GetEffectiveLevels(true, pos);
            if (levels.Count == 0) return 0m;

            decimal bestAsk = PriceAt(lastBook.Asks, 0);
            for (int i = 0; i < levels.Count; i++)
            {
                decimal desired = levels[i] + settings.Tick;
                if (i + 1 < levels.Count &&
                    Math.Abs(levels[i + 1] - desired) < Epsilon)
                    desired += settings.Tick;

                if (bestAsk > 0m && desired >= bestAsk) continue;
                return desired;
            }
            return 0m;
        }

        private decimal GetClimbPriceSell(int pos)
        {
            List<decimal> levels = GetEffectiveLevels(false, pos);
            if (levels.Count == 0) return 0m;

            decimal bestBid = PriceAt(lastBook.Bids, 0);
            for (int i = 0; i < levels.Count; i++)
            {
                decimal desired = levels[i] - settings.Tick;
                if (i + 1 < levels.Count &&
                    Math.Abs(levels[i + 1] - desired) < Epsilon)
                    desired -= settings.Tick;

                if (bestBid > 0m && desired <= bestBid) continue;
                return desired;
            }
            return 0m;
        }

        private void ModifyOrder(decimal newPrice)
        {
            if (!IsOrderActive())
            {
                log("MOD BLOCCO 1: ordine NON attivo");
                return;
            }
            if (!string.Equals(orderCode, order.OrderCode, StringComparison.OrdinalIgnoreCase))
            {
                log("MOD BLOCCO 2: MyOrderId != nOrdine");
                return;
            }
            if (!string.IsNullOrWhiteSpace(expectedInstrumentCode))
            {
                string actual = order.MarketCode + "." + order.InstrumentCode;
                if (!string.Equals(actual, expectedInstrumentCode,
                    StringComparison.OrdinalIgnoreCase))
                {
                    log("MOD BLOCCO 3: strumento diverso. Ordine=" + actual +
                        ", atteso=" + expectedInstrumentCode);
                    return;
                }
            }
            if (string.IsNullOrWhiteSpace(mySide) ||
                mySide != order.Side)
            {
                log("MOD BLOCCO 4: lato non coincide");
                return;
            }
            if (Math.Abs(realPrice - order.PriceLimit) > Epsilon)
            {
                log("MOD BLOCCO 5: prezzo reale non coincide con OrderData.PriceLimit");
                return;
            }

            int pos = GetPosition(mySide, realPrice);
            if (pos < 0)
            {
                log("MOD BLOCCO 6: ordine non trovato nel book a " + F(realPrice));
                return;
            }

            decimal sizeAhead = GetSizeAhead(mySide, pos);
            if (modReason != "Maintain" && sizeAhead < settings.MaxSizeAhead)
            {
                log("MOD BLOCCO 7: sizeAhead (" + F(sizeAhead) +
                    ") sotto soglia ma Reason=" + modReason);
                return;
            }

            if (mySide == "Buy" && newPrice > settings.LimitBidAsk)
            {
                log("MOD BLOCCO 8: BUY supera limite");
                return;
            }
            if (mySide == "Sell" && newPrice < settings.LimitBidAsk)
            {
                log("MOD BLOCCO 9: SELL supera limite");
                return;
            }

            decimal bestAsk = PriceAt(lastBook.Asks, 0);
            decimal bestBid = PriceAt(lastBook.Bids, 0);

            if (mySide == "Buy" && bestAsk > 0m && newPrice >= bestAsk)
            {
                log("MOD BLOCCO 10: Crossing Ask");
                return;
            }
            if (mySide == "Sell" && bestBid > 0m && newPrice <= bestBid)
            {
                log("MOD BLOCCO 11: Crossing Bid");
                return;
            }

            // Solo diagnostica: nessun invio al Bridge e nessuna modifica.
            log("SIMULAZIONE MODIFYORDER: ordine " + orderCode +
                ", lato " + mySide + ", prezzo attuale " + F(realPrice) +
                ", nuovo prezzo proposto " + F(newPrice) +
                ", motivo " + modReason + ". Nessun ordine modificato.");
            requestedPrice = newPrice;
            proposalReady = true;
            ModificationProposed?.Invoke(newPrice, modReason);

        }

        private bool IsOrderActive()
        {
            return myStatus == "A" || myStatus == "P";
        }

        private static decimal PriceAt(BookLevelSnapshot[] levels, int index)
        {
            if (levels == null || index < 0 || index >= levels.Length ||
                levels[index] == null || !levels[index].Price.HasValue)
                return 0m;
            return levels[index].Price.Value;
        }

        private static decimal QuantityAt(BookLevelSnapshot[] levels, int index)
        {
            if (levels == null || index < 0 || index >= levels.Length ||
                levels[index] == null || !levels[index].Quantity.HasValue)
                return 0m;
            return levels[index].Quantity.Value;
        }

        private static string F(decimal value)
        {
            return value.ToString("0.########", CultureInfo.InvariantCulture);
        }
    }
}
