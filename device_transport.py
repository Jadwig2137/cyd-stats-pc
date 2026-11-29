"""Wi-Fi and framed USB-serial transports for CYD PC Stats."""

from __future__ import annotations

import binascii
import json
import struct
import threading
import time


MAGIC = b"CYD2"
FRAME_VERSION = 1
BAUD_RATE = 921600
MAX_PAYLOAD = 32 * 1024
HEADER = struct.Struct("<4sBBHII")

HELLO = 1
STATUS_REQUEST = 2
TELEMETRY = 3
DISPLAY_CONFIG = 4
ARTWORK = 5
TIME_SYNC = 6
SET_MODE = 7
ACK = 8
NACK = 9
STATUS = 10
MEDIA_COMMAND = 11

MODES = {"wifi_only", "usb_only", "usb_preferred"}
USB_BRIDGES = {
    (0x1A86, 0x7523),  # CH340
    (0x1A86, 0x55D4),  # CH9102
    (0x10C4, 0xEA60),  # CP210x
}


class TransportError(RuntimeError):
    pass


def encode_frame(message_type, sequence, payload=b""):
    payload = bytes(payload)
    if len(payload) > MAX_PAYLOAD:
        raise ValueError("serial payload exceeds 32 KB")
    crc = binascii.crc32(payload) & 0xFFFFFFFF
    return HEADER.pack(MAGIC, FRAME_VERSION, message_type, sequence, len(payload), crc) + payload


def decode_frame(data):
    if len(data) < HEADER.size:
        raise ValueError("incomplete serial frame")
    magic, version, message_type, sequence, length, expected_crc = HEADER.unpack_from(data)
    if magic != MAGIC or version != FRAME_VERSION or length > MAX_PAYLOAD:
        raise ValueError("invalid serial frame header")
    if len(data) != HEADER.size + length:
        raise ValueError("invalid serial frame length")
    payload = data[HEADER.size:]
    if (binascii.crc32(payload) & 0xFFFFFFFF) != expected_crc:
        raise ValueError("serial frame CRC mismatch")
    return message_type, sequence, payload


def serial_ports():
    """Return likely CYD ports first, followed by other serial ports."""
    try:
        from serial.tools import list_ports
    except ImportError:
        return []
    ports = list(list_ports.comports())
    ports.sort(key=lambda port: ((port.vid, port.pid) not in USB_BRIDGES, port.device))
    return [port.device for port in ports]


def known_serial_ports():
    """Return only serial ports matching known CYD USB-UART bridge VID/PIDs."""
    try:
        from serial.tools import list_ports
    except ImportError:
        return []
    ports = list(list_ports.comports())
    return sorted(port.device for port in ports if (port.vid, port.pid) in USB_BRIDGES)


def automatic_serial_ports():
    """Prefer known CYD USB bridges without probing unrelated COM devices."""
    try:
        from serial.tools import list_ports
    except ImportError:
        return []
    ports = list(list_ports.comports())
    known = [port.device for port in ports if (port.vid, port.pid) in USB_BRIDGES]
    return sorted(known) if known else sorted(port.device for port in ports)


class SerialTransport:
    name = "usb"

    def __init__(self, token, port="auto", timeout=1.5):
        self.token = token
        self.requested_port = port or "auto"
        self.timeout = timeout
        self.serial = None
        self.port = None
        self.sequence = 0
        self.commands = []
        self._rx_buffer = bytearray()
        self._lock = threading.RLock()

    @property
    def connected(self):
        return bool(self.serial and self.serial.is_open)

    def close(self):
        with self._lock:
            if self.serial is not None:
                try:
                    self.serial.close()
                except Exception:
                    pass
                finally:
                    self.serial = None
                    self.port = None
            self._rx_buffer.clear()

    def connect(self):
        try:
            import serial
        except ImportError as exc:
            raise TransportError("pyserial is required for USB mode") from exc
        candidates = automatic_serial_ports() if self.requested_port.lower() == "auto" else [self.requested_port]
        if not candidates:
            raise TransportError("no serial ports found")
        errors = []
        for port in candidates:
            try:
                candidate = serial.Serial(port, BAUD_RATE, timeout=0.05, write_timeout=1)
                try:
                    candidate.dtr = False
                    candidate.rts = False
                except Exception:
                    pass
                candidate.reset_input_buffer()
                self.serial, self.port = candidate, port
                self._rx_buffer.clear()
                # Opening a USB bridge can reset the ESP32. Retry while it boots.
                deadline = time.monotonic() + max(3.0, self.timeout)
                while time.monotonic() < deadline:
                    try:
                        response_type, payload = self._request(
                            HELLO,
                            json.dumps({"token": self.token}, separators=(",", ":")).encode(),
                            {ACK},
                            timeout=0.7,
                            retries=0,
                        )
                        if response_type == ACK:
                            return self
                    except (TransportError, OSError):
                        if not self.connected:
                            break
                        time.sleep(0.15)
                raise TransportError("CYD handshake timed out")
            except Exception as exc:
                errors.append(f"{port}: {exc}")
                self.close()
        raise TransportError("; ".join(errors))

    def _next_sequence(self):
        self.sequence = (self.sequence + 1) & 0xFFFF
        return self.sequence or self._next_sequence()

    def _read_frame(self, deadline):
        zero_crc = binascii.crc32(b"") & 0xFFFFFFFF
        while time.monotonic() < deadline:
            idx = self._rx_buffer.find(MAGIC)
            if idx == -1:
                if len(self._rx_buffer) >= len(MAGIC):
                    del self._rx_buffer[: -(len(MAGIC) - 1)]
            else:
                if idx > 0:
                    del self._rx_buffer[:idx]
                if len(self._rx_buffer) >= HEADER.size:
                    _, version, message_type, sequence, length, expected_crc = HEADER.unpack_from(self._rx_buffer)
                    if version != FRAME_VERSION or length > MAX_PAYLOAD or (length == 0 and expected_crc != zero_crc):
                        del self._rx_buffer[:1]
                        continue
                    total_size = HEADER.size + length
                    if len(self._rx_buffer) >= total_size:
                        payload = bytes(self._rx_buffer[HEADER.size:total_size])
                        del self._rx_buffer[:total_size]
                        if (binascii.crc32(payload) & 0xFFFFFFFF) != expected_crc:
                            raise TransportError("serial response CRC mismatch")
                        return message_type, sequence, payload

            try:
                waiting = getattr(self.serial, "in_waiting", 0) or 0
                to_read = max(1, min(int(waiting), 4096))
                chunk = self.serial.read(to_read)
            except OSError as exc:
                raise TransportError(f"serial read failed: {exc}") from exc
            if chunk:
                self._rx_buffer.extend(chunk)
        raise TransportError("serial response timed out")

    def _request_once(self, message_type, payload, expected, timeout):
        sequence = self._next_sequence()
        try:
            self.serial.write(encode_frame(message_type, sequence, payload))
            self.serial.flush()
        except OSError as exc:
            raise TransportError(f"serial write failed: {exc}") from exc
        deadline = time.monotonic() + (timeout or self.timeout)
        while time.monotonic() < deadline:
            received_type, received_sequence, received_payload = self._read_frame(deadline)
            if received_type == MEDIA_COMMAND:
                self.commands.append(received_payload.decode("utf-8", "replace"))
                continue
            if received_sequence != sequence:
                continue
            if received_type == NACK:
                raise TransportError(received_payload.decode("utf-8", "replace") or "device rejected frame")
            if received_type in expected:
                return received_type, received_payload
        raise TransportError("serial request timed out")

    def _request(self, message_type, payload=b"", expected=(ACK,), timeout=None, retries=1):
        with self._lock:
            if not self.connected:
                raise TransportError("USB transport is disconnected")
            attempts = max(1, 1 + retries)
            for attempt in range(attempts):
                try:
                    return self._request_once(message_type, payload, expected, timeout)
                except TransportError as exc:
                    if attempt + 1 < attempts and "timed out" in str(exc).lower():
                        self._rx_buffer.clear()
                        continue
                    raise

    def configure(self, mode):
        if mode not in MODES:
            raise ValueError("unknown transport mode")
        self._request(SET_MODE, mode.encode("ascii"))
        self._request(TIME_SYNC, json.dumps({"epoch": int(time.time())}).encode())

    def status(self):
        _, payload = self._request(STATUS_REQUEST, expected={STATUS})
        return json.loads(payload.decode("utf-8"))

    def send_telemetry(self, payload):
        self._request(TELEMETRY, json.dumps(payload, separators=(",", ":")).encode("utf-8"))
        return True

    def send_display_config(self, payload):
        self._request(DISPLAY_CONFIG, json.dumps(payload, separators=(",", ":")).encode("utf-8"))
        return True

    def send_artwork(self, artwork_id, artwork):
        identifier = artwork_id.encode("ascii")
        if not identifier or len(identifier) > 40:
            raise ValueError("invalid artwork id")
        self._request(ARTWORK, bytes([len(identifier)]) + identifier + artwork, timeout=6.0)
        return True

    def drain_commands(self):
        with self._lock:
            commands, self.commands = self.commands, []
            return commands
