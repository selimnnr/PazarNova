namespace Kutuva.Payments;

public record SplitInput(string SellerId, int GrossKurus, int? CommissionBps = null, string? SubMerchantKey = null);

public static class LedgerEngine
{
    public static List<PaymentSplit> ComputeSplits(Guid paymentId, IReadOnlyList<SplitInput> inputs, int subtotalKurus, int defaultCommissionBps)
    {
        var splits = new List<PaymentSplit>();
        if (inputs.Count == 0)
        {
            splits.Add(new PaymentSplit
            {
                PaymentId = paymentId,
                SellerId = "platform",
                GrossKurus = subtotalKurus,
                CommissionBps = 0,
                PlatformFeeKurus = 0,
                SellerNetKurus = subtotalKurus
            });
            return splits;
        }

        foreach (var g in inputs.GroupBy(x => string.IsNullOrWhiteSpace(x.SellerId) ? "platform" : x.SellerId.Trim()))
        {
            var seller = g.Key;
            var gross = g.Sum(x => x.GrossKurus);
            if (gross <= 0) continue;
            var bps = seller == "platform"
                ? 0
                : Math.Clamp(g.FirstOrDefault(x => x.CommissionBps.HasValue)?.CommissionBps ?? defaultCommissionBps, 0, 5000);
            var fee = (int)Math.Round(gross * (bps / 10_000m), MidpointRounding.AwayFromZero);
            var subMerchantKey = g.Select(x => x.SubMerchantKey?.Trim()).FirstOrDefault(k => !string.IsNullOrEmpty(k)) ?? "";
            splits.Add(new PaymentSplit
            {
                PaymentId = paymentId,
                SellerId = seller,
                SubMerchantKey = subMerchantKey,
                GrossKurus = gross,
                CommissionBps = bps,
                PlatformFeeKurus = fee,
                SellerNetKurus = gross - fee
            });
        }
        return splits;
    }

    public static List<LedgerEntry> BuildCaptureEntries(PaymentTransaction tx)
    {
        var now = DateTime.UtcNow;
        var entries = new List<LedgerEntry>();
        foreach (var s in tx.Splits)
        {
            if (s.SellerNetKurus > 0)
            {
                entries.Add(new LedgerEntry
                {
                    PaymentId = tx.Id,
                    OrderId = tx.OrderId,
                    SellerId = s.SellerId,
                    EntryType = LedgerTypes.SaleSellerNet,
                    AmountKurus = s.SellerNetKurus,
                    CreatedUtc = now
                });
            }
            if (s.PlatformFeeKurus > 0)
            {
                entries.Add(new LedgerEntry
                {
                    PaymentId = tx.Id,
                    OrderId = tx.OrderId,
                    SellerId = "platform",
                    EntryType = LedgerTypes.SalePlatformFee,
                    AmountKurus = s.PlatformFeeKurus,
                    CreatedUtc = now
                });
            }
        }
        if (tx.ShippingKurus > 0)
        {
            entries.Add(new LedgerEntry
            {
                PaymentId = tx.Id,
                OrderId = tx.OrderId,
                SellerId = "platform",
                EntryType = LedgerTypes.SaleShipping,
                AmountKurus = tx.ShippingKurus,
                CreatedUtc = now
            });
        }
        return entries;
    }

    public static List<LedgerEntry> BuildRefundEntries(PaymentTransaction tx, IReadOnlyList<LedgerEntry> existingEntries, int refundKurus)
    {
        var now = DateTime.UtcNow;
        // Compute remaining positive balance per (SellerId, RefundType) bucket so repeated partial refunds stay exact.
        var buckets = new List<(string SellerId, string RefundType, int Remaining)>();
        var grouped = existingEntries
            .GroupBy(e => (e.SellerId, Bucket: MapBucket(e.EntryType)))
            .Select(g => (g.Key.SellerId, g.Key.Bucket, Remaining: g.Sum(x => x.AmountKurus)))
            .Where(x => x.Remaining > 0)
            .OrderByDescending(x => x.Remaining)
            .ToList();

        foreach (var item in grouped)
            buckets.Add((item.SellerId, item.Bucket, item.Remaining));

        var totalRemaining = buckets.Sum(b => b.Remaining);
        if (totalRemaining <= 0 || refundKurus <= 0) return [];

        var allocations = new int[buckets.Count];
        if (refundKurus >= totalRemaining)
        {
            for (int i = 0; i < buckets.Count; i++) allocations[i] = buckets[i].Remaining;
        }
        else
        {
            int allocated = 0;
            for (int i = 0; i < buckets.Count; i++)
            {
                var share = (int)((long)refundKurus * buckets[i].Remaining / totalRemaining);
                share = Math.Min(share, buckets[i].Remaining);
                allocations[i] = share;
                allocated += share;
            }
            int remainder = refundKurus - allocated;
            for (int i = 0; i < buckets.Count && remainder > 0; i++)
            {
                var room = buckets[i].Remaining - allocations[i];
                if (room <= 0) continue;
                var add = Math.Min(room, remainder);
                allocations[i] += add;
                remainder -= add;
            }
        }

        var result = new List<LedgerEntry>();
        for (int i = 0; i < buckets.Count; i++)
        {
            if (allocations[i] <= 0) continue;
            result.Add(new LedgerEntry
            {
                PaymentId = tx.Id,
                OrderId = tx.OrderId,
                SellerId = buckets[i].SellerId,
                EntryType = buckets[i].RefundType,
                AmountKurus = -allocations[i],
                CreatedUtc = now
            });
        }
        return result;
    }

    static string MapBucket(string entryType) => entryType switch
    {
        LedgerTypes.SaleSellerNet or LedgerTypes.RefundSellerNet => LedgerTypes.RefundSellerNet,
        LedgerTypes.SalePlatformFee or LedgerTypes.RefundPlatformFee => LedgerTypes.RefundPlatformFee,
        _ => LedgerTypes.RefundShipping
    };
}
