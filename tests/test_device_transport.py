import binascii
import json
import struct
import sys
import types
import unittest
from unittest import mock

import device_transport


class FakeSerialPort:
    def __init__(self, rx_chunks=None, close_error=None, write_errors=0):
        self.rx_chunks = list(rx_chunks or [])
        self.close_error = close_error
        self.write_errors = write_errors
        self.is_open = True
        self.written = bytearray()
        self.reset_calls = 0

    @property
    def in_waiting(self):
        return len(self.rx_chunks[0]) if self.rx_chunks else 0

    def reset_input_buffer(self):
        self.reset_calls += 1

    def write(self, data):
        if self.write_errors > 0:
            self.write_errors -= 1
            raise OSError("serial write failed")
        self.written.extend(data)
        return len(data)

    def flush(self):
        return None

    def read(self, size):
        if not self.rx_chunks:
            return b""
        chunk = self.rx_chunks.pop(0)
        if len(chunk) > size:
            self.rx_chunks.insert(0, chunk[size:])
            return chunk[:size]
        return chunk

    def close(self):
        self.is_open = False
        if self.close_error is not None:
            raise self.close_error


class DeviceTransportTests(unittest.TestCase):
    def test_frame_round_trip_preserves_binary_payload(self):
        payload = b"\x00\xffjpeg\x00data"
        encoded = device_transport.encode_frame(device_transport.ARTWORK, 42, payload)
        message_type, sequence, decoded = device_transport.decode_frame(encoded)
        self.assertEqual((message_type, sequence, decoded), (device_transport.ARTWORK, 42, payload))

    def test_frame_rejects_corrupt_payload(self):
        encoded = bytearray(device_transport.encode_frame(device_transport.TELEMETRY, 7, b"{}"))
        encoded[-1] ^= 0xFF
        with self.assertRaisesRegex(ValueError, "CRC"):
            device_transport.decode_frame(bytes(encoded))

    def test_frame_rejects_oversized_declared_length(self):
        header = struct.pack(
            "<4sBBHII",
            device_transport.MAGIC,
            device_transport.FRAME_VERSION,
            device_transport.TELEMETRY,
            1,
            device_transport.MAX_PAYLOAD + 1,
            binascii.crc32(b"") & 0xFFFFFFFF,
        )
        with self.assertRaisesRegex(ValueError, "header"):
            device_transport.decode_frame(header)

    def test_port_discovery_helpers_filter_and_sort_usb_bridges(self):
        ports = [
            types.SimpleNamespace(device="COM9", vid=0x1234, pid=0x5678),
            types.SimpleNamespace(device="COM7", vid=0x1A86, pid=0x7523),
            types.SimpleNamespace(device="COM3", vid=0x10C4, pid=0xEA60),
        ]
        list_ports_mod = types.SimpleNamespace(comports=lambda: list(ports))
        serial_tools_mod = types.ModuleType("serial.tools")
        serial_tools_mod.list_ports = list_ports_mod
        serial_mod = types.ModuleType("serial")
        serial_mod.tools = serial_tools_mod

        with mock.patch.dict(
            sys.modules,
            {"serial": serial_mod, "serial.tools": serial_tools_mod, "serial.tools.list_ports": list_ports_mod},
        ):
            self.assertEqual(device_transport.known_serial_ports(), ["COM3", "COM7"])
            self.assertEqual(device_transport.automatic_serial_ports(), ["COM3", "COM7"])
            self.assertEqual(device_transport.serial_ports(), ["COM3", "COM7", "COM9"])

    def test_close_swallows_serial_errors_and_clears_state(self):
        transport = device_transport.SerialTransport("tok")
        transport.serial = FakeSerialPort(close_error=OSError("port gone"))
        transport.port = "COM7"
        transport._rx_buffer.extend(b"junk")

        transport.close()
        self.assertFalse(transport.connected)
        self.assertIsNone(transport.serial)
        self.assertIsNone(transport.port)
        self.assertEqual(transport._rx_buffer, bytearray())

    def test_next_sequence_wraps_from_0xffff_to_1(self):
        transport = device_transport.SerialTransport("tok")
        transport.sequence = 0xFFFE
        self.assertEqual(transport._next_sequence(), 0xFFFF)
        self.assertEqual(transport._next_sequence(), 1)

    def test_read_frame_resyncs_past_noise_false_magic_and_bad_zero_crc(self):
        transport = device_transport.SerialTransport("tok")
        bad_version = struct.pack("<4sBBHII", b"CYD2", 99, device_transport.ACK, 1, 0, 0)
        bad_zero_crc = struct.pack("<4sBBHII", b"CYD2", 1, device_transport.ACK, 1, 0, 12345)
        valid = device_transport.encode_frame(device_transport.ACK, 1, b'{"ok":true}')
        noise_and_valid = b"boot log...\r\n" + bad_version + b"CYD2" + bad_zero_crc + valid
        transport.serial = FakeSerialPort([noise_and_valid[:11], noise_and_valid[11:30], noise_and_valid[30:]])

        msg_type, seq, payload = transport._read_frame(device_transport.time.monotonic() + 2.0)
        self.assertEqual((msg_type, seq, payload), (device_transport.ACK, 1, b'{"ok":true}'))

    def test_request_buffers_media_commands_skips_stale_seq_and_raises_on_nack(self):
        transport = device_transport.SerialTransport("tok")
        media_cmd = device_transport.encode_frame(device_transport.MEDIA_COMMAND, 0, b"next")
        stale_ack = device_transport.encode_frame(device_transport.ACK, 99, b"")
        matching_status = device_transport.encode_frame(device_transport.STATUS, 1, b'{"firmware":"3.0.0"}')
        transport.serial = FakeSerialPort([media_cmd + stale_ack + matching_status])

        self.assertEqual(transport.status(), {"firmware": "3.0.0"})
        self.assertEqual(transport.drain_commands(), ["next"])
        self.assertEqual(transport.drain_commands(), [])

        nack = device_transport.encode_frame(device_transport.NACK, 2, b"unauthorized")
        transport.serial = FakeSerialPort([nack])
        with self.assertRaisesRegex(device_transport.TransportError, "unauthorized"):
            transport._request(device_transport.TELEMETRY, b"{}")

    def test_configure_and_send_artwork_validation(self):
        transport = device_transport.SerialTransport("tok")
        ack1 = device_transport.encode_frame(device_transport.ACK, 1, b"")
        ack2 = device_transport.encode_frame(device_transport.ACK, 2, b"")
        transport.serial = FakeSerialPort([ack1, ack2])
        transport.configure("usb_only")

        with self.assertRaises(ValueError):
            transport.configure("bluetooth")
        with self.assertRaises(ValueError):
            transport.send_artwork("", b"\xff\xd8")
        with self.assertRaises(ValueError):
            transport.send_artwork("x" * 41, b"\xff\xd8")

        ack3 = device_transport.encode_frame(device_transport.ACK, 3, b"")
        transport.serial = FakeSerialPort([ack3])
        self.assertTrue(transport.send_artwork("art-1", b"\xff\xd8jpeg"))
        msg_type, seq, payload = device_transport.decode_frame(bytes(transport.serial.written))
        self.assertEqual((msg_type, seq), (device_transport.ARTWORK, 3))
        self.assertEqual(payload, b"\x05art-1\xff\xd8jpeg")

    def test_connect_retries_during_esp32_boot_and_handles_write_errors(self):
        ack = device_transport.encode_frame(device_transport.ACK, 2, b'{"ok":true}')
        fake_port = FakeSerialPort(rx_chunks=[ack], write_errors=1)
        serial_mod = types.ModuleType("serial")
        serial_mod.Serial = mock.Mock(return_value=fake_port)

        with mock.patch.dict(sys.modules, {"serial": serial_mod}), mock.patch.object(
            device_transport.time, "sleep"
        ):
            transport = device_transport.SerialTransport("tok", port="COM7", timeout=1.0).connect()
        self.assertTrue(transport.connected)
        self.assertEqual(transport.port, "COM7")
        self.assertEqual(device_transport.SerialTransport("tok").timeout, 1.5)
        self.assertFalse(fake_port.dtr)
        self.assertFalse(fake_port.rts)
        self.assertEqual(fake_port.reset_calls, 1)

    def test_request_retries_once_on_timeout(self):
        transport = device_transport.SerialTransport("tok", timeout=0.05)
        ack_seq2 = device_transport.encode_frame(device_transport.ACK, 2, b'{"ok":true}')
        transport.serial = FakeSerialPort(rx_chunks=[])
        with mock.patch.object(
            transport,
            "_read_frame",
            side_effect=[
                device_transport.TransportError("serial response timed out"),
                (device_transport.ACK, 2, b'{"ok":true}'),
            ],
        ) as read_mock:
            msg_type, payload = transport._request(device_transport.TELEMETRY, b"{}")
        self.assertEqual((msg_type, payload), (device_transport.ACK, b'{"ok":true}'))
        self.assertEqual(read_mock.call_count, 2)


if __name__ == "__main__":
    unittest.main()
