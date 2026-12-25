
using System;

namespace TradingSystemMonitor
{
    public class OrderData
    {
        public string OrderCode { get; set; }
        public int StatusPriority { get; set; }

        public string Status { get; set; }
        public string OperationType { get; set; }
        public string OrderType { get; set; }

        public string MarketCode { get; set; }
        public string InstrumentCode { get; set; }

        public decimal PriceLimit { get; set; }
        public decimal Quantity { get; set; }
        public decimal ExecutedQuantity { get; set; }
        public decimal AverageExecutedPrice { get; set; }

        public string ValidDate { get; set; }

        public bool CanBeModified { get; set; }
        public bool CanBeDeleted { get; set; }


        public decimal RemainingQuantity
        {
            get
            {
                if (!IsActive)
                    return 0m;

                decimal remaining = Quantity - ExecutedQuantity;
                return remaining > 0m ? remaining : 0m;
            }
        }

        public bool IsBuy
        {
            get { return OperationType == "0"; }
        }

        public bool IsSell
        {
            get { return OperationType == "1"; }
        }

        public string Side
        {
            get
            {
                if (IsBuy) return "Buy";
                if (IsSell) return "Sell";
                return "";
            }
        }

        public bool IsActive
        {
            get
            {
                return Status == "A" || Status == "P";
            }
        }

        public OrderData Clone()
        {
            return (OrderData)MemberwiseClone();
        }
    }
}
