using System.Collections;
using Beatmap.Base;
using NUnit.Framework;
using SimpleJSON;
using Tests.Infrastructure;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Tests.Editor
{
    public class DenseWallLoadingTest
    {
        private bool previousAnimations;
        private int previousChunkDistance;
        private AudioTimeSyncController clock;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            yield return TestUtils.LoadMap(3);
            previousAnimations = Settings.Instance.Animations;
            previousChunkDistance = Settings.Instance.ChunkDistance;
            Settings.Instance.Animations = true;
            clock = Object.FindAnyObjectByType<AudioTimeSyncController>();
        }

        [UnityTest]
        public IEnumerator DenseEditWindowKeepsNearbyAndCrossingWalls()
        {
            var obstacles = new JSONArray();
            for (var index = 0; index < 4000; index++)
            {
                obstacles.Add(Wall(150f + index * 0.006f));
            }
            obstacles.Add(Wall(100f, 80f));
            yield return TestUtils.ReloadMap(3, new JSONObject
            {
                ["version"] = "3.2.0", ["obstacles"] = obstacles
            }, songLengthSeconds: 200);
            clock = Object.FindAnyObjectByType<AudioTimeSyncController>();
            Object.FindAnyObjectByType<UIMode>().SetUIMode(UIModeType.Normal, false);
            clock.MoveToJsonTime(162f);
            yield return null;
            var walls = Object.FindAnyObjectByType<ObstacleGridContainer>();
            Assert.That(walls.LoadedContainers.Count, Is.LessThanOrEqualTo(2200),
                "Dense wall maps should shorten the edit window instead of loading the entire chunk range.");
            foreach (var wall in walls.MapObjects)
            {
                if (wall.JsonTime >= 160.5f && wall.JsonTime <= 163f || wall.JsonTime == 100f)
                {
                    Assert.That(walls.LoadedContainers.ContainsKey(wall), Is.True,
                        "Nearby walls and walls crossing the window must remain editable.");
                }
            }
        }

        [UnityTest]
        public IEnumerator DenseEditPlaybackPreparesDistantWallsGradually()
        {
            var obstacles = new JSONArray();
            for (var index = 0; index < 4000; index++)
            {
                obstacles.Add(Wall(150f + index * 0.006f));
            }
            yield return TestUtils.ReloadMap(3, new JSONObject
            {
                ["version"] = "3.2.0", ["obstacles"] = obstacles
            }, songLengthSeconds: 200);
            clock = Object.FindAnyObjectByType<AudioTimeSyncController>();
            Object.FindAnyObjectByType<UIMode>().SetUIMode(UIModeType.Normal, false);
            clock.MoveToJsonTime(162f);
            yield return null;
            var walls = Object.FindAnyObjectByType<ObstacleGridContainer>();
            walls.RefreshPool(-10f, -5f, true);
            var distantSpawns = 0;
            void CountDistantSpawn(BaseObject wall)
            {
                if (wall.SongBpmTime > 163f)
                {
                    distantSpawns++;
                }
            }
            walls.OnContainerSpawned += CountDistantSpawn;
            try
            {
                TestUtils.StartDeterministicPlaybackAtSongBpmTime(clock, 162f);
                clock.enabled = false;
                walls.RefreshPool(false);
                Assert.That(distantSpawns, Is.GreaterThan(0));
                Assert.That(distantSpawns, Is.LessThanOrEqualTo(32),
                    "Preparing distant edit-mode walls should not grow the pool in one large burst.");
                foreach (var wall in walls.MapObjects)
                {
                    if (wall.JsonTime >= 161f && wall.JsonTime <= 163f)
                    {
                        Assert.That(walls.LoadedContainers.ContainsKey(wall), Is.True);
                    }
                }
            }
            finally
            {
                walls.OnContainerSpawned -= CountDistantSpawn;
            }
        }

        [UnityTest]
        public IEnumerator EarlyPlaybackPreloadsAreSpreadAcrossFramesButFinishBeforeSpawn()
        {
            var obstacles = new JSONArray();
            for (var index = 0; index < 200; index++)
            {
                obstacles.Add(Wall(20f));
            }
            yield return TestUtils.ReloadMap(3, new JSONObject
            {
                ["version"] = "3.2.0", ["obstacles"] = obstacles
            });
            clock = Object.FindAnyObjectByType<AudioTimeSyncController>();
            clock.MoveToJsonTime(0f);
            Object.FindAnyObjectByType<UIMode>().SetUIMode(UIModeType.Playing, false);
            var walls = Object.FindAnyObjectByType<ObstacleGridContainer>();
            var spawn = walls.MapObjects[0].SpawnSongBpmTime;
            clock.MoveToSongBpmTime(spawn - 1f);
            TestUtils.StartDeterministicPlaybackAtSongBpmTime(clock, spawn - 1f);
            clock.enabled = false;
            Assert.That(walls.LoadedContainers.Count, Is.GreaterThan(0));
            Assert.That(walls.LoadedContainers.Count, Is.LessThanOrEqualTo(32),
                "The early preload window should not activate a whole stacked group in one frame.");
            TestUtils.AdvanceDeterministicPlaybackAtSongBpmTime(clock, spawn);
            Assert.That(walls.LoadedContainers.Count, Is.EqualTo(200),
                "Preload throttling must never postpone walls beyond their actual spawn time.");
            yield break;
        }

        // With more than 2,000 walls in the chunk window the dense edit clamp must not push the window's
        // lower bound past the cursor: a long wall still crossing the cursor has to stay editable even
        // when every dense wall starts in the future.
        [UnityTest]
        public IEnumerator DenseFutureWallsKeepWallCrossingCursor()
        {
            // Long wall spans song beats 18-31 (crossing the cursor at 30); every dense wall starts at
            // beat 32 or later but still inside the [20, 40] chunk window so the count exceeds 2,000.
            var obstacles = new JSONArray();
            obstacles.Add(Wall(18f, 13f));
            for (var index = 0; index < 2001; index++)
                obstacles.Add(Wall(32f + index * 0.004f));

            Settings.Instance.ChunkDistance = 5;
            yield return TestUtils.ReloadMap(3, new JSONObject
            {
                ["version"] = "3.2.0",
                ["bpmEvents"] = BpmEvents(0f, 100f),
                ["obstacles"] = obstacles
            }, beatsPerMinute: 100f);
            clock = Object.FindAnyObjectByType<AudioTimeSyncController>();
            Object.FindAnyObjectByType<UIMode>().SetUIMode(UIModeType.Normal, false);
            var walls = Object.FindAnyObjectByType<ObstacleGridContainer>();
            var crossingWall = walls.MapObjects.Find(wall => wall.JsonTime == 18f);
            Assert.That(crossingWall, Is.Not.Null,
                "The long wall crossing the cursor must be part of the loaded map.");

            clock.MoveToSongBpmTime(30f);
            yield return null;
            yield return null;

            Assert.That(walls.LoadedContainers.Count, Is.LessThan(walls.MapObjects.Count),
                "The dense edit window must have clamped, otherwise this does not exercise the cursor containment.");
            Assert.That(walls.LoadedContainers.ContainsKey(crossingWall), Is.True,
                "Dense walls entirely in the future must not push the window's lower bound past the cursor "
                    + "and hide the wall spanning song beats 18-31 at cursor beat 30.");
        }

        // Wall spans are measured in song beats: a BPM change stretching a wall's duration must not drop
        // it from the dense edit window while it still crosses the cursor.
        [UnityTest]
        public IEnumerator DenseWallsWithBpmChangeKeepWallCrossingCursor()
        {
            // 120 BPM, halftime to 60 BPM at beat 8: the wall at JSON beat 16 with duration 4 reaches JSON
            // beat 20 but song beat 32. 500 dense walls at song beats 29.000-29.998 plus 1,501 more at
            // 30.000-39.000 clamp the lower bound to 29 while the wall still crosses the cursor at 30.
            var obstacles = new JSONArray();
            obstacles.Add(Wall(16f, 4f));
            for (var index = 0; index < 500; index++)
                obstacles.Add(Wall(18.5f + index * 0.001f));
            for (var index = 0; index < 1501; index++)
                obstacles.Add(Wall(19f + index * 0.003f));

            Settings.Instance.ChunkDistance = 5;
            yield return TestUtils.ReloadMap(3, new JSONObject
            {
                ["version"] = "3.2.0",
                ["bpmEvents"] = BpmEvents(0f, 120f, 8f, 60f),
                ["obstacles"] = obstacles
            }, beatsPerMinute: 120f);
            clock = Object.FindAnyObjectByType<AudioTimeSyncController>();
            Object.FindAnyObjectByType<UIMode>().SetUIMode(UIModeType.Normal, false);
            var walls = Object.FindAnyObjectByType<ObstacleGridContainer>();
            var crossingWall = walls.MapObjects.Find(wall => wall.JsonTime == 16f);
            Assert.That(crossingWall, Is.Not.Null,
                "The long wall crossing the cursor must be part of the loaded map.");
            Assert.That(crossingWall.DurationSongBpmTime, Is.EqualTo(8f).Within(0.001f),
                "The BPM change must stretch the wall's duration to 8 song beats (24-32).");

            clock.MoveToSongBpmTime(30f);
            yield return null;
            yield return null;

            Assert.That(walls.LoadedContainers.Count, Is.LessThan(walls.MapObjects.Count),
                "The dense edit window must have clamped, otherwise this does not exercise the cursor containment.");
            Assert.That(walls.LoadedContainers.ContainsKey(crossingWall), Is.True,
                "The wall ending at song beat 32 crosses the cursor at 30; measuring its span with the "
                    + "JSON duration (24 + 4 = 28) wrongly drops it once the dense lower bound reaches 29.");
        }

        private static JSONArray BpmEvents(params float[] beatBpmPairs)
        {
            var events = new JSONArray();
            for (var index = 0; index < beatBpmPairs.Length; index += 2)
            {
                events.Add(new JSONObject
                {
                    ["b"] = beatBpmPairs[index],
                    ["m"] = beatBpmPairs[index + 1]
                });
            }
            return events;
        }

        private static JSONObject Wall(float beat, float duration = 0.1f) => new()
        {
            ["b"] = beat, ["x"] = 0, ["y"] = 0, ["d"] = duration, ["w"] = 1, ["h"] = 1
        };

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (clock != null)
            {
                if (clock.IsPlaying)
                {
                    TestUtils.PauseDeterministicPlayback(clock);
                }
                clock.enabled = true;
            }
            Object.FindAnyObjectByType<UIMode>().SetUIMode(UIModeType.Normal, false);
            Object.FindAnyObjectByType<CameraManager>().SelectCamera(CameraType.Editing);
            Settings.Instance.Animations = previousAnimations;
            Settings.Instance.ChunkDistance = previousChunkDistance;
            yield return TestUtils.ReloadMap(3, new JSONObject { ["version"] = "3.2.0" });
        }
    }
}
