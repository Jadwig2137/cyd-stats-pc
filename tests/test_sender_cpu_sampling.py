import unittest
from unittest import mock

import send_stats


class FakeProcess:
    def __init__(self, pid):
        self.pid = pid
        self.info = {"name": f"process-{pid}"}
        self.cpu_calls = 0
        self.memory_calls = 0

    def cpu_percent(self, interval=None):
        self.cpu_calls += 1
        return float(self.pid)

    def memory_info(self):
        self.memory_calls += 1
        return type("Memory", (), {"rss": self.pid * 1024})()


class FakePsutil:
    def __init__(self, processes):
        self.processes = processes
        self.list_calls = 0

    def process_iter(self, attrs):
        self.list_calls += 1
        return iter(self.processes)


class ProcessSamplingTests(unittest.TestCase):
    def setUp(self):
        self.processes = [FakeProcess(pid) for pid in range(1, 31)]
        self.psutil = FakePsutil(self.processes)
        self.patchers = [
            mock.patch.object(send_stats, "_cached_process_stats", []),
            mock.patch.object(send_stats, "_process_handles", []),
            mock.patch.object(send_stats, "_process_stats_by_pid", {}),
            mock.patch.object(send_stats, "_process_stats_cursor", 0),
            mock.patch.object(send_stats, "_process_list_checked_at", 0.0),
        ]
        for patcher in self.patchers:
            patcher.start()

    def tearDown(self):
        for patcher in reversed(self.patchers):
            patcher.stop()

    def test_cpu_queries_are_batched_and_memory_is_limited_to_top_five(self):
        result = send_stats._update_process_stats(self.psutil, 100.0)

        self.assertEqual(sum(process.cpu_calls for process in self.processes), 24)
        self.assertEqual(sum(process.memory_calls for process in self.processes), 5)
        self.assertEqual([item["name"] for item in result], [
            "process-24", "process-23", "process-22", "process-21", "process-20"
        ])

        send_stats._update_process_stats(self.psutil, 101.0)
        self.assertEqual(sum(process.cpu_calls for process in self.processes), 48)
        self.assertEqual(self.psutil.list_calls, 1)


if __name__ == "__main__":
    unittest.main()
