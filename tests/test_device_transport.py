import binascii
import struct
import unittest

import device_transport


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


if __name__ == "__main__":
    unittest.main()
