using System;
using System.Globalization;
using SellaBridgeLoginTest;
using TradingSystemMonitor;

namespace TradingSystemVirtual.Strategy
{
    public sealed class StrategyResult
    {
        public bool IsValid { get; set; }
        public string Message { get; set; }
        public string Reason { get; set; }
        public int Position { get; set; } // 1-based book level
        public decimal SizeAhead { get; set; }
        public decimal? TheoreticalPrice { get; set; }
        public string Detail { get; set; }
    }

    /// <summary>
    /// Porting read-only della logica Maintain/Climb del sorgente originale.
    /// Non contiene alcuna chiamata a OrderManager o funzioni dispositive.
    /// </summary>
    public static class StrategyCalculator
    {
        private const decimal Epsilon = 0.00001m;

        public static StrategyResult Calculate(OrderData order, BookSnapshot book, StrategySettings settings)
        {
            if (order == null) return Invalid("Ordine non disponibile.");
            if (book == null || book.Bids == null || book.Asks == null) return Invalid("Book non disponibile.");
            if (!order.IsActive) return Invalid("Ordine non attivo: calcolo sospeso.");
            if (order.RemainingQuantity <= 0m) return Invalid("Quantità residua nulla.");
            if (!order.IsBuy && !order.IsSell) return Invalid("Lato ordine non riconosciuto (OperationType diverso da Buy/Sell).");

            bool buy = order.IsBuy;
            BookLevelSnapshot[] side = buy ? book.Bids : book.Asks;
            BookLevelSnapshot[] opposite = buy ? book.Asks : book.Bids;
            int position = FindPosition(side, order.PriceLimit);
            if (position < 0)
                return Invalid("Ordine non individuato nei 5 livelli del lato " + (buy ? "BID" : "ASK") + ".");

            decimal sizeAhead = GetSizeAhead(side, position, order.RemainingQuantity, settings, buy);
            bool maintain = sizeAhead < settings.MaxSizeAhead;
            string reason = maintain ? "MAINTAIN" : "CLIMB";
            decimal? target = maintain
                ? GetMaintainPrice(side, opposite, position, order.RemainingQuantity, settings, buy)
                : GetClimbPrice(side, opposite, position, order.RemainingQuantity, settings, buy);

            if (!target.HasValue)
            {
                return new StrategyResult
                {
                    IsValid = true,
                    Message = "Nessun prezzo teorico valido",
                    Reason = reason,
                    Position = position + 1,
                    SizeAhead = sizeAhead,
                    TheoreticalPrice = null,
                    Detail = "Nessun livello utile entro LimitBidAsk oppure il prezzo teorico attraverserebbe il lato opposto del book."
                };
            }

            if (buy && target.Value > settings.LimitBidAsk + Epsilon)
                return Invalid("Prezzo teorico escluso: supera LimitBidAsk.", position + 1, sizeAhead, reason);
            if (!buy && target.Value < settings.LimitBidAsk - Epsilon)
                return Invalid("Prezzo teorico escluso: inferiore a LimitBidAsk.", position + 1, sizeAhead, reason);

            return new StrategyResult
            {
                IsValid = true,
                Message = "Calcolo completato",
                Reason = reason,
                Position = position + 1,
                SizeAhead = sizeAhead,
                TheoreticalPrice = target,
                Detail = maintain
                    ? "Quantità davanti sotto soglia: applicata la logica Maintain."
                    : "Quantità davanti pari o superiore alla soglia: applicata la logica Climb."
            };
        }

        private static int FindPosition(BookLevelSnapshot[] levels, decimal price)
        {
            for (int i = 0; i < levels.Length; i++)
                if (levels[i] != null && levels[i].Price.HasValue && Math.Abs(levels[i].Price.Value - price) < Epsilon)
                    return i;
            return -1;
        }

        private static decimal GetSizeAhead(BookLevelSnapshot[] levels, int position, decimal remaining, StrategySettings settings, bool buy)
        {
            decimal size = 0m;
            for (int i = 0; i <= position && i < levels.Length; i++)
            {
                decimal qty = Quantity(levels[i]);
                if (qty <= 0m) continue;
                if (i == position)
                {
                    qty -= remaining;
                    if (qty <= 0m) continue;
                }
                decimal price = Price(levels[i]);
                if (price == 0m) continue;
                decimal improved = buy ? price + settings.Tick : price - settings.Tick;
                if (buy && improved > settings.LimitBidAsk + Epsilon) continue;
                if (!buy && improved < settings.LimitBidAsk - Epsilon) continue;
                size += qty;
            }
            return size;
        }

        private static decimal? GetMaintainPrice(BookLevelSnapshot[] levels, BookLevelSnapshot[] opposite, int position, decimal remaining, StrategySettings settings, bool buy)
        {
            decimal[] effective = GetEffectiveLevels(levels, position, remaining, settings, buy);
            if (effective.Length == 0) return null;
            decimal desired = buy ? effective[0] + settings.Tick : effective[0] - settings.Tick;
            if (effective.Length > 1 && Math.Abs((buy ? desired : desired) - effective[1]) < Epsilon)
                desired += buy ? settings.Tick : -settings.Tick;
            decimal oppositeBest = BestPrice(opposite);
            if (oppositeBest > 0m && (buy ? desired >= oppositeBest : desired <= oppositeBest)) return null;
            return desired;
        }

        private static decimal? GetClimbPrice(BookLevelSnapshot[] levels, BookLevelSnapshot[] opposite, int position, decimal remaining, StrategySettings settings, bool buy)
        {
            decimal[] effective = GetEffectiveLevels(levels, position, remaining, settings, buy);
            if (effective.Length == 0) return null;
            decimal oppositeBest = BestPrice(opposite);
            for (int i = 0; i < effective.Length; i++)
            {
                decimal desired = buy ? effective[i] + settings.Tick : effective[i] - settings.Tick;
                if (i + 1 < effective.Length && Math.Abs(effective[i + 1] - desired) < Epsilon)
                    desired += buy ? settings.Tick : -settings.Tick;
                if (oppositeBest > 0m && (buy ? desired >= oppositeBest : desired <= oppositeBest)) continue;
                return desired;
            }
            return null;
        }

        private static decimal[] GetEffectiveLevels(BookLevelSnapshot[] levels, int position, decimal remaining, StrategySettings settings, bool buy)
        {
            decimal cumulative = 0m;
            decimal[] found = new decimal[2];
            int count = 0;
            for (int i = 0; i < levels.Length; i++)
            {
                decimal qty = Quantity(levels[i]);
                if (qty <= 0m) continue;
                decimal basePrice = Price(levels[i]);
                if (basePrice == 0m) continue;
                decimal improved = buy ? basePrice + settings.Tick : basePrice - settings.Tick;
                if (buy && improved > settings.LimitBidAsk + Epsilon) continue;
                if (!buy && improved < settings.LimitBidAsk - Epsilon) continue;
                if (i == position)
                {
                    qty -= remaining;
                    if (qty <= 0m) continue;
                }
                cumulative += qty;
                if (cumulative < settings.MaxSizeAhead) continue;
                found[count++] = basePrice;
                if (count == 2) break;
            }
            if (count == 0) return new decimal[0];
            if (count == 1) return new decimal[] { found[0] };
            return found;
        }

        private static decimal Quantity(BookLevelSnapshot level)
        {
            return level != null && level.Quantity.HasValue ? level.Quantity.Value : 0m;
        }

        private static decimal Price(BookLevelSnapshot level)
        {
            return level != null && level.Price.HasValue ? level.Price.Value : 0m;
        }

        private static decimal BestPrice(BookLevelSnapshot[] levels)
        {
            if (levels == null || levels.Length == 0) return 0m;
            return Price(levels[0]);
        }

        private static StrategyResult Invalid(string message, int position = 0, decimal sizeAhead = 0m, string reason = null)
        {
            return new StrategyResult { IsValid = false, Message = message, Position = position, SizeAhead = sizeAhead, Reason = reason, Detail = message };
        }
    }
}
