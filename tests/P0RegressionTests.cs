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

            // P0 grid density limits + unified spacing ranges.
            check(CityPlanLimits.ClampPrimary(1) == 200, "primary below minimum clamps up");
            check(CityPlanLimits.ClampPrimary(0) == 0, "zero disables spacing");
            check(CityPlanLimits.ClampPrimary(-5) == 0, "negative spacing disables");
            check(CityPlanLimits.ClampPrimary(99999) == 3000, "primary clamps at max");
            check(CityPlanLimits.ClampSecondary(99999) == 2000, "secondary clamps at max");
            check(CityPlanLimits.ClampLocal(99999) == 1000, "local clamps at max");
            check(CityPlanLimits.ClampSecondary(1) == 200, "secondary below minimum clamps up");
            check(CityPlanLimits.ClampLocal(1) == 200, "local below minimum clamps up");
            check(CityPlanLimits.MaxWaterDepth == 5f && CityPlanLimits.MaxWaterDepthCm == 500, "water depth range unified");
            check(CityPlanLimits.MaxCrossingSpacing == 3000, "crossing spacing max unified");
            check(CityPlanLimits.MaxObstacleClearance == 50 && CityPlanLimits.MaxRiverBankClearance == 50, "clearance max unified");
            check(CityPlanLimits.MinJunctionClearance == 20 && CityPlanLimits.MaxJunctionClearance == 120, "junction clearance range unified");
            check(!CityPlanLimits.IsPlanTimedOut(0f, 59.9f, 60f), "plan timeout not reached");
            check(CityPlanLimits.IsPlanTimedOut(0f, 60f, 60f), "plan timeout reached");
            check(CityPlanLimits.IsPlanTimedOut(10f, 71f, 60f), "plan timeout after start offset");
            check(CityPlanLimits.EdgeCount(65, 65) == 8192, "default grid edge count");
            check(!CityPlanLimits.ExceedsGrid(65, 65, out long defaultEdges) && defaultEdges == 8192, "default grid allowed");
            check(CityPlanLimits.ExceedsGrid(105, 105, out long denseEdges) && denseEdges == 21632, "dense grid rejected");
            check(CityPlanLimits.ExceedsGrid(2, 101, out _), "axis line limit enforced");
            check(CityPlanLimits.ExceedsGrid(1, 1, out _), "single-axis grid rejected");
            check(!CityPlanLimits.ExceedsGrid(2, 2, out _), "minimal grid allowed");
            check(CityPlanLimits.ExceedsPieceLimit(30001), "piece limit enforced");
            check(!CityPlanLimits.ExceedsPieceLimit(30000), "piece limit boundary allowed");
            check(CityPlanLimits.ClampServiceSpacing(0) == CityPlanLimits.MinServiceSpacing, "service spacing clamps low");
            check(CityPlanLimits.ClampServiceSpacing(99999) == CityPlanLimits.MaxServiceSpacing, "service spacing clamps high");
            check(CityPlanLimits.ClampServiceSpacing(1000) == 1000, "service spacing accepts in-range value");
            check(CityMakerServiceTypes.All.Length == 11, "service list has exactly 11 types");
            check(CityMakerServiceTypes.PrefabNames.Count == 11, "service prefab names unique");
            var serviceConfigKeys = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var serviceType in CityMakerServiceTypes.All)
            {
                check(!string.IsNullOrEmpty(serviceType.ConfigKey), "service type has config key");
                check(serviceConfigKeys.Add(serviceType.ConfigKey), "service config key unique: " + serviceType.ConfigKey);
                check(serviceType.DefaultSpacing >= CityPlanLimits.MinServiceSpacing, "service default spacing within range: " + serviceType.Label);
                check(serviceType.DefaultSpacing <= CityPlanLimits.MaxServiceSpacing, "service default spacing within max: " + serviceType.Label);
            }
            string[] expectedServicePrefabs =
            {
                "MedicalClinic01", "Hospital01", "Crematorium01", "ElementarySchool01", "HighSchool01",
                "University01", "FireStation01", "PoliceStation01", "CityPark01", "TelecomTower01",
                "ParkingHall02",
            };
            foreach (string expectedPrefab in expectedServicePrefabs)
            {
                check(CityMakerServiceTypes.PrefabNames.Contains(expectedPrefab), "service list includes " + expectedPrefab);
            }
            check(!CityMakerServiceTypes.PrefabNames.Contains("College01"), "unlisted building not in service list");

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

            // Query floats reject NaN/Infinity instead of propagating them.
            var finite = new BridgeRequest();
            finite.Query["v"] = "NaN";
            check(!finite.TryGetFloat("v", out _), "NaN query rejected");
            finite.Query["v"] = "Infinity";
            check(!finite.TryGetFloat("v", out _), "Infinity query rejected");
            finite.Query["v"] = "-Infinity";
            check(!finite.TryGetFloat("v", out _), "-Infinity query rejected");
            finite.Query["v"] = "1.25";
            check(finite.TryGetFloat("v", out float finiteValue) && Math.Abs(finiteValue - 1.25f) < 1e-6f, "finite float accepted");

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

                // Dirty auto-recovery only when the ledger was updated at/after the marker.
                DateTime markerTime = new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc);
                string marker = markerTime.ToString("o") + " build started";
                check(LedgerDirtyMarker.ShouldAutoRecover(marker, markerTime), "equal timestamp auto-recovers");
                check(LedgerDirtyMarker.ShouldAutoRecover(marker, markerTime.AddSeconds(1)), "newer ledger auto-recovers");
                check(!LedgerDirtyMarker.ShouldAutoRecover(marker, markerTime.AddSeconds(-1)), "older ledger stays dirty");
                check(!LedgerDirtyMarker.ShouldAutoRecover("no timestamp", markerTime), "malformed marker stays dirty");

                // Typed plan POCO keeps the existing HTTP JSON field names.
                var piece = new CityPlanPiece
                {
                    Group = "surface:primary",
                    Role = "surface",
                    Prefab = "XL Road Divided",
                    X1 = 1f, Z1 = 2f, X2 = 3f, Z2 = 4f, E1 = 0f, E2 = 0f, Length = 5f,
                };
                string pieceJson = Newtonsoft.Json.JsonConvert.SerializeObject(piece);
                check(pieceJson.Contains("\"group\":\"surface:primary\"") && pieceJson.Contains("\"prefab\":\"XL Road Divided\""),
                    "piece JSON names preserved");
                var demolition = new CityPlanDemolition
                {
                    Prefab = "Large Road", Index = 7, Version = 3, X1 = 1f, Z1 = 2f, X2 = 3f, Z2 = 4f,
                };
                string demoJson = Newtonsoft.Json.JsonConvert.SerializeObject(demolition);
                check(demoJson.Contains("\"index\":7") && demoJson.Contains("\"version\":3"), "demolition JSON names preserved");

                // Failed atomic write surfaces the error and leaves no temp file.
                string blockedDir = Path.Combine(dir, "not-a-directory");
                File.WriteAllText(blockedDir, "x");
                bool threw = false;
                try
                {
                    AtomicFile.WriteAllText(Path.Combine(blockedDir, "state.json"), "v");
                }
                catch
                {
                    threw = true;
                }
                check(threw, "atomic write failure surfaces exception");
                check(!File.Exists(Path.Combine(blockedDir, "state.json.tmp")), "failed atomic write leaves no temp");
            }
            finally
            {
                Directory.Delete(dir, true);
            }

            return checks;
        }
    }
}
