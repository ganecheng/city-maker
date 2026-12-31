using System;
using System.IO;

namespace CS2MCP
{
    public static class P0RegressionTests
    {
        public static int Run()
        {
            int checks = 0;
            Action<bool, string> check = (condition, message) =>
            {
                if (!condition) throw new Exception(message);
                checks++;
            };

            // P0 grid density limits.
            check(CityPlanLimits.ClampSpacing(1, CityPlanLimits.MinLocalSpacing) == 200, "spacing below minimum clamps up");
            check(CityPlanLimits.ClampSpacing(0, CityPlanLimits.MinLocalSpacing) == 0, "zero disables spacing");
            check(CityPlanLimits.ClampSpacing(-5, CityPlanLimits.MinLocalSpacing) == 0, "negative spacing disables");
            check(CityPlanLimits.ClampSpacing(99999, CityPlanLimits.MinPrimarySpacing) == 5000, "spacing clamps at max");
            check(CityPlanLimits.EdgeCount(65, 65) == 8192, "default grid edge count");
            check(!CityPlanLimits.ExceedsGrid(65, 65, out long defaultEdges) && defaultEdges == 8192, "default grid allowed");
            check(CityPlanLimits.ExceedsGrid(105, 105, out long denseEdges) && denseEdges == 21632, "dense grid rejected");
            check(CityPlanLimits.ExceedsGrid(2, 101, out _), "axis line limit enforced");
            check(CityPlanLimits.ExceedsGrid(1, 1, out _), "single-axis grid rejected");
            check(!CityPlanLimits.ExceedsGrid(2, 2, out _), "minimal grid allowed");
            check(CityPlanLimits.ExceedsPieceLimit(30001), "piece limit enforced");
            check(!CityPlanLimits.ExceedsPieceLimit(30000), "piece limit boundary allowed");

            // P0 request expiry / cancellation.
            var fresh = new BridgeRequest();
            check(!fresh.IsExpired, "fresh request not expired");
            fresh.ExpiresUtc = DateTime.UtcNow.AddMilliseconds(-1);
            check(fresh.IsExpired, "past deadline expires request");
            var cancelled = new BridgeRequest();
            cancelled.Cancel();
            check(cancelled.IsExpired, "cancelled request expires");
            var pending = new BridgeRequest();
            check(pending.WaitForResponse(10) == null, "wait times out without completion");
            pending.Complete(BridgeResponse.Error(400, "expired"));
            check(pending.IsCompleted && pending.Result != null && pending.Result.Status == 400, "complete records response");
            check(pending.WaitForResponse(100) != null, "completed response returned immediately");

            // P0 atomic config/ledger writes keep the previous good copy.
            string dir = Path.Combine(Path.GetTempPath(), "city-maker-p0-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string path = Path.Combine(dir, "state.json");
                AtomicFile.WriteAllText(path, "v1");
                check(File.ReadAllText(path) == "v1", "first atomic write");
                check(!File.Exists(path + ".tmp"), "temp file cleaned after first write");
                AtomicFile.WriteAllText(path, "v2");
                check(File.ReadAllText(path) == "v2", "second atomic write");
                check(File.ReadAllText(path + ".bak") == "v1", "previous good copy kept as .bak");
                check(!File.Exists(path + ".tmp"), "temp file cleaned after replace");
                check(!File.Exists(Path.Combine(dir, "state.json.tmp")), "no leftover temp file");
            }
            finally
            {
                Directory.Delete(dir, true);
            }

            return checks;
        }
    }
}
