import unittest
from unittest import mock

import send_stats


class FakeProcess:
    def __init__(self, pid, create_time=1000.0, fail_cpu=False):
        self.pid = pid
        self._create_time = create_time
        self.fail_cpu = fail_cpu
        self.info = {"name": f"process-{pid}"}
        self.cpu_calls = 0
        self.memory_calls = 0

    def create_time(self):
        return self._create_time

    def cpu_percent(self, interval=None):
        self.cpu_calls += 1
        if self.fail_cpu:
            raise RuntimeError("NoSuchProcess")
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
        self.processes = [FakeProcess(0)] + [FakeProcess(pid) for pid in range(1, 31)]
        self.psutil = FakePsutil(self.processes)
        self.patchers = [
            mock.patch.object(send_stats, "_cached_process_stats", []),
            mock.patch.object(send_stats, "_process_handles", []),
            mock.patch.object(send_stats, "_process_stats_by_pid", {}),
            mock.patch.object(send_stats, "_process_stats_cursor", 0),
            mock.patch.object(send_stats, "_process_list_checked_at", None),
        ]
        for patcher in self.patchers:
            patcher.start()

    def tearDown(self):
        for patcher in reversed(self.patchers):
            patcher.stop()

    def test_cpu_queries_are_batched_memory_limited_and_pid_zero_skipped(self):
        result = send_stats._update_process_stats(self.psutil, 100.0)

        self.assertEqual(self.processes[0].cpu_calls, 0)
        self.assertEqual(sum(process.cpu_calls for process in self.processes), 24)
        self.assertEqual(sum(process.memory_calls for process in self.processes), 5)
        self.assertEqual([item["name"] for item in result], [
            "process-24", "process-23", "process-22", "process-21", "process-20"
        ])

        send_stats._update_process_stats(self.psutil, 101.0)
        self.assertEqual(sum(process.cpu_calls for process in self.processes), 48)
        self.assertEqual(self.psutil.list_calls, 1)

    def test_retains_existing_process_handles_across_10s_refresh_and_cleans_dead_pids(self):
        send_stats._update_process_stats(self.psutil, 100.0)
        first_batch_handle = send_stats._process_handles[0]

        # Simulate a 10s refresh with fresh Process wrappers for the same (pid, create_time)
        # while PID 24 exited and PID 10 fails cpu_percent.
        refreshed = [FakeProcess(pid) for pid in range(1, 31) if pid != 24]
        self.psutil.processes = refreshed
        send_stats._process_handles[9].fail_cpu = True

        result = send_stats._update_process_stats(self.psutil, 111.0)
        self.assertEqual(self.psutil.list_calls, 2)
        self.assertIs(send_stats._process_handles[0], first_batch_handle)
        self.assertNotIn(24, send_stats._process_stats_by_pid)
        self.assertNotIn(10, send_stats._process_stats_by_pid)
        self.assertNotIn("process-24", [item["name"] for item in result])


if __name__ == "__main__":
    unittest.main()
