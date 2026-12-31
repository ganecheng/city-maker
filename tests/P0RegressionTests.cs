using System;
using System.IO;
using System.Threading.Tasks;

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

            // Async completion + cancel callbacks (simulates waiter/timeout teardown).
            int cancelCallbacks = 0;
            var cancellable = new BridgeRequest();
            cancellable.OnCancel(() => cancelCallbacks++);
            cancellable.Cancel();
            cancellable.Cancel();
            check(cancelCallbacks == 1, "cancel callback runs exactly once");
            var lateCancel = new BridgeRequest();
            lateCancel.Cancel();
            bool lateCallback = false;
            lateCancel.OnCancel(() => lateCallback = true);
            check(lateCallback, "cancel callback registered after cancellation runs immediately");
            var asyncRequest = new BridgeRequest();
            Task completion = Task.Run(() =>
            {
                System.Threading.Thread.Sleep(20);
                asyncRequest.Complete(BridgeResponse.Error(200, "async-done"));
            });
            BridgeResponse asyncResponse = asyncRequest.WaitForResponse(2000);
            check(asyncResponse != null && asyncResponse.Status == 200, "async worker completion unblocks waiter");
            check(completion.Wait(2000), "async completion task finished");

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

                // Recovery path: corrupt main is quarantined, .bak heals main, .bak stays intact.
                AtomicFile.WriteAllText(path, "v3");
                check(File.ReadAllText(path) == "v3" && File.ReadAllText(path + ".bak") == "v2", "third write rotates backup");
                File.WriteAllText(path, "corrupt");
                check(AtomicFile.HealFromBackup(path), "heal from backup succeeds");
                check(File.ReadAllText(path) == "v2", "main healed from .bak");
                check(File.ReadAllText(path + ".bak") == "v2", "good backup preserved during heal");
                check(File.ReadAllText(path + ".corrupt") == "corrupt", "corrupt main quarantined as .corrupt");
                check(!File.Exists(path + ".heal"), "heal temp file cleaned");
                check(!AtomicFile.HealFromBackup(Path.Combine(dir, "missing.json")), "heal without backup returns false");

                // Repeated corruption must preserve both quarantined copies.
                File.WriteAllText(path, "corrupt2");
                check(AtomicFile.HealFromBackup(path), "second heal succeeds");
                check(File.ReadAllText(path) == "v2", "second heal restores main");
                check(File.ReadAllText(path + ".corrupt") == "corrupt", "first corrupt copy kept");
                check(Directory.GetFiles(dir, "state.json.corrupt-*").Length >= 1, "second corrupt copy kept uniquely");

                // Dirty sidecar marker lifecycle (persisted across a simulated restart).
                string ledger = Path.Combine(dir, "ledger-test.json");
                check(LedgerDirtyMarker.TryRead(ledger) == null, "missing dirty marker reads null");
                LedgerDirtyMarker.Mark(ledger, "build started");
                string dirty = LedgerDirtyMarker.TryRead(ledger);
                check(dirty != null && dirty.Contains("build started"), "dirty marker persisted and readable");
                check(File.Exists(LedgerDirtyMarker.PathFor(ledger)), "dirty marker file exists");
                check(LedgerDirtyMarker.Clear(ledger), "dirty marker clears");
                check(LedgerDirtyMarker.TryRead(ledger) == null, "cleared dirty marker reads null");
                check(LedgerDirtyMarker.Clear(ledger), "clearing missing dirty marker is safe");
                LedgerDirtyMarker.Mark(ledger, new string('x', 200));
                string longDirty = LedgerDirtyMarker.TryRead(ledger);
                check(longDirty.Length <= 161 && longDirty.EndsWith("…"), "dirty reason truncated");
            }
            finally
            {
                Directory.Delete(dir, true);
            }

            return checks;
        }
    }
}
