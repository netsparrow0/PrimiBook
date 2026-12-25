using System;

namespace TradingSystemVirtual.Strategy
{
    /// <summary>Parametri locali del calcolo teorico, senza invio o modifica ordini.</summary>
    public sealed class StrategySettings
    {
        private readonly object _sync = new object();
        private decimal _limitBidAsk;
        private decimal _maxSizeAhead;
        private readonly decimal _tick;

        public StrategySettings(decimal limitBidAsk, decimal maxSizeAhead, decimal tick)
        {
            if (limitBidAsk <= 0m) throw new ArgumentOutOfRangeException("limitBidAsk", "LimitBidAsk deve essere maggiore di zero.");
            if (maxSizeAhead < 0m) throw new ArgumentOutOfRangeException("maxSizeAhead", "MaxSizeAhead non può essere negativo.");
            if (tick <= 0m) throw new ArgumentOutOfRangeException("tick", "Tick deve essere maggiore di zero.");
            _limitBidAsk = limitBidAsk;
            _maxSizeAhead = maxSizeAhead;
            _tick = tick;
        }

        public decimal LimitBidAsk
        {
            get { lock (_sync) return _limitBidAsk; }
            set
            {
                if (value <= 0m) throw new ArgumentOutOfRangeException("value", "LimitBidAsk deve essere maggiore di zero.");
                lock (_sync) _limitBidAsk = value;
            }
        }

        public decimal MaxSizeAhead
        {
            get { lock (_sync) return _maxSizeAhead; }
            set
            {
                if (value < 0m) throw new ArgumentOutOfRangeException("value", "MaxSizeAhead non può essere negativo.");
                lock (_sync) _maxSizeAhead = value;
            }
        }

        public decimal Tick { get { return _tick; } }
    }
}
