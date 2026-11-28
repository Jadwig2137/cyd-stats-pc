import types
import unittest
from unittest import mock

import send_stats


SAMPLE_LHM_TREE = {
    "Text": "Sensor",
    "Children": [
        {
            "Text": "DESKTOP-TEST",
            "Children": [
                {
                    "Text": "AMD Ryzen 7 7800X3D",
                    "ImageURL": "images_icon/cpu.png",
                    "Children": [
                        {
                            "Text": "Temperatures",
                            "Children": [
                                {"Text": "Core (Tctl/Tdie)", "Value": "62,5 °C", "Type": "Temperature"},
                                {"Text": "CPU Package", "Value": "61,0 °C", "Type": "Temperature"},
                                {"Text": "Core TjMax", "Value": "89,0 °C", "Type": "Temperature"},
                            ],
                        }
                    ],
                },
                {
                    "Text": "AMD Radeon RX 7900 XT",
                    "ImageURL": "images_icon/ati.png",
                    "Children": [
                        {
                            "Text": "Load",
                            "Children": [
                                {"Text": "GPU Core", "Value": "78,4 %", "Type": "Load"},
                            ],
                        },
                        {
                            "Text": "Temperatures",
                            "Children": [
                                {"Text": "GPU Core", "Value": "64,2 °C", "Type": "Temperature"},
                                {"Text": "GPU Hot Spot", "Value": "79,0 °C", "Type": "Temperature"},
                            ],
                        },
                        {
                            "Text": "Data",
                            "Children": [
                                {"Text": "GPU Memory Used", "Value": "5120,0 MB", "Type": "SmallData"},
                                {"Text": "GPU Memory Total", "Value": "20,0 GB", "Type": "SmallData"},
                            ],
                        },
                        {
                            "Text": "Controls",
                            "Children": [
                                {"Text": "GPU Fan", "Value": "45,0 %", "Type": "Control"},
                            ],
                        },
                        {
                            "Text": "Powers",
                            "Children": [
                                {"Text": "GPU Package", "Value": "215,5 W", "Type": "Power"},
                            ],
                        },
                    ],
                },
            ],
        }
    ],
}


class SensorCollectionTests(unittest.TestCase):
    def setUp(self):
        self.patchers = [
            mock.patch.object(send_stats, "_lhm_cache", {"at": None, "retry_after": 0.0, "data": {}}),
            mock.patch.object(send_stats, "_gputil_retry_after", 0.0),
            mock.patch.object(send_stats, "_last_temperature_check", None),
            mock.patch.object(send_stats, "_cached_temperature", None),
        ]
        for patcher in self.patchers:
            patcher.start()

    def tearDown(self):
        for patcher in reversed(self.patchers):
            patcher.stop()

    def test_parse_lhm_http_tree_handles_comma_decimals_units_and_amd_gpu(self):
        parsed = send_stats._parse_lhm_http_tree(SAMPLE_LHM_TREE)
        self.assertEqual(parsed["cpu"]["temperature_c"], 62.5)
        self.assertEqual(
            parsed["gpu"],
            {
                "usage_percent": 78.4,
                "temperature_c": 64.2,
                "vram_used_bytes": 5120 * 1024 * 1024,
                "vram_total_bytes": 20 * 1024 * 1024 * 1024,
                "fan_percent": 45.0,
                "power_watts": 215.5,
            },
        )

    def test_get_lhm_stats_caches_and_applies_15s_failure_backoff(self):
        with mock.patch.object(send_stats, "LHM_ENABLED", True), mock.patch.object(
            send_stats, "_read_lhm_http", return_value=None
        ) as http_reader, mock.patch.object(
            send_stats, "_read_lhm_wmi", return_value=None
        ) as wmi_reader, mock.patch.object(
            send_stats.time, "monotonic", side_effect=[100.0, 105.0, 116.0]
        ):
            self.assertEqual(send_stats.get_lhm_stats(), {})
            self.assertEqual(send_stats.get_lhm_stats(), {})
            self.assertEqual(http_reader.call_count, 1)
            self.assertEqual(wmi_reader.call_count, 1)

            self.assertEqual(send_stats.get_lhm_stats(), {})
            self.assertEqual(http_reader.call_count, 2)

        with mock.patch.object(send_stats, "LHM_ENABLED", False), mock.patch.object(
            send_stats, "_read_lhm_http"
        ) as disabled_http:
            self.assertEqual(send_stats.get_lhm_stats(force=True), {})
            disabled_http.assert_not_called()

    def test_get_gpu_stats_merges_nvml_with_lhm_and_cools_down_gputil(self):
        nvml_partial = {
            "usage_percent": 50.0,
            "temperature_c": 60.0,
            "vram_used_bytes": 2_000_000_000,
            "vram_total_bytes": 8_000_000_000,
            "fan_percent": None,
            "power_watts": None,
        }
        lhm_payload = {
            "gpu": {
                "usage_percent": 99.0,
                "temperature_c": 99.0,
                "fan_percent": 38.0,
                "power_watts": 140.0,
            }
        }
        with mock.patch.object(send_stats, "_nvml_stats", return_value=dict(nvml_partial)), mock.patch.object(
            send_stats, "get_lhm_stats", return_value=lhm_payload
        ):
            merged = send_stats.get_gpu_stats()
        self.assertEqual(merged["usage_percent"], 50.0)
        self.assertEqual(merged["fan_percent"], 38.0)
        self.assertEqual(merged["power_watts"], 140.0)

        fake_gputil = types.SimpleNamespace(getGPUs=mock.Mock(return_value=[]))
        with mock.patch.object(send_stats, "_nvml_stats", return_value={}), mock.patch.object(
            send_stats, "get_lhm_stats", return_value={}
        ), mock.patch.object(
            send_stats, "_optional_import", return_value=fake_gputil
        ), mock.patch.object(
            send_stats.time, "monotonic", side_effect=[200.0, 210.0, 231.0]
        ):
            send_stats.get_gpu_stats()
            send_stats.get_gpu_stats()
            self.assertEqual(fake_gputil.getGPUs.call_count, 1)
            send_stats.get_gpu_stats()
            self.assertEqual(fake_gputil.getGPUs.call_count, 2)

    def test_get_system_stats_uses_lhm_cpu_temp_and_keeps_empty_top_processes(self):
        fake_psutil = types.SimpleNamespace(
            virtual_memory=lambda: types.SimpleNamespace(used=100, total=200, available=100, percent=50.0),
            net_io_counters=lambda: types.SimpleNamespace(bytes_sent=0, bytes_recv=0),
            disk_io_counters=lambda: types.SimpleNamespace(read_bytes=0, write_bytes=0),
            boot_time=lambda: 100.0,
            cpu_percent=lambda interval=None: 12.5,
        )
        with mock.patch.object(send_stats, "_optional_import", return_value=fake_psutil), mock.patch.object(
            send_stats, "get_lhm_stats", return_value={"cpu": {"temperature_c": 58.5}}
        ), mock.patch.object(send_stats, "get_cpu_usage", return_value=12.5):
            stats = send_stats.get_system_stats()
        self.assertEqual(stats["cpu"]["temperature_c"], 58.5)
        self.assertEqual(stats["top_processes"], [])

        payload = send_stats.build_telemetry(stats, {}, {"state": "stopped"})
        self.assertEqual(payload["system"]["top_processes"], [])


if __name__ == "__main__":
    unittest.main()
