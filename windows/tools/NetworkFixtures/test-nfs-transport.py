#!/usr/bin/env python3
"""Read-only loopback RPC fixture: exercise the exact libnfs DLL during mount.
No real exports, credentials, mounts, or external endpoints are used.
"""
import argparse
import ctypes
import os
from pathlib import Path
import socket
import struct
import threading
from collections import Counter

def u32(*args):
    return struct.pack("!" + "I" * len(args), *args)

def u64(*args):
    return struct.pack("!" + "Q" * len(args), *args)

def exact(s, n):
    data = bytearray()
    while len(data) < n:
        b = s.recv(n - len(data))
        if not b:
            if not data:
                return None
            raise RuntimeError("Truncated RPC record")
        data.extend(b)
    return bytes(data)

def record(s):
    data = bytearray()
    while True:
        marker = exact(s, 4)
        if marker is None:
            return None
        size, = struct.unpack("!I", marker)
        n = size & 0x7fffffff
        if n > 65536 or len(data) + n > 65536:
            raise RuntimeError("Unexpected RPC request size")
        part = exact(s, n)
        if part is None:
            raise RuntimeError("Truncated RPC payload")
        data.extend(part)
        if size & 0x80000000:
            return bytes(data)

def args_offset(data):
    off = 24
    for _ in range(2):
        _, n = struct.unpack_from("!II", data, off)
        off += 8 + ((n + 3) & ~3)
        if off > len(data):
            raise RuntimeError("Invalid RPC authentication field")
    return off

class Fixture:
    def __init__(self, auto):
        self.listeners = {}
        self.threads = []
        self.errors = []
        self.calls = Counter()
        self.stopping = threading.Event()
        self.lock = threading.Lock()
        try:
            for name in (["mount", "nfs", "portmap"] if auto else ["mount", "nfs"]):
                s = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
                self.listeners[name] = s
                if os.name == "nt":
                    s.setsockopt(socket.SOL_SOCKET, socket.SO_EXCLUSIVEADDRUSE, 1)
                s.bind(("127.0.0.1", 111 if name == "portmap" else 0))
                s.listen(8)
                s.settimeout(0.25)
            self.ports = {name: s.getsockname()[1] for name, s in self.listeners.items()}
            for name, listener in self.listeners.items():
                t = threading.Thread(target=self.serve, args=(name, listener), daemon=True)
                t.start()
                self.threads.append(t)
        except BaseException:
            self.close()
            raise

    def close(self):
        self.stopping.set()
        for listener in self.listeners.values():
            listener.close()
        for thread in self.threads:
            thread.join(3)

    def serve(self, name, listener):
        try:
            while not self.stopping.is_set():
                try:
                    sock, _ = listener.accept()
                except socket.timeout:
                    continue
                except OSError:
                    if self.stopping.is_set():
                        return
                    raise
                with sock:
                    sock.settimeout(5)
                    replied = False
                    while not self.stopping.is_set():
                        try:
                            data = record(sock)
                        except ConnectionResetError:
                            # libnfs uses SO_LINGER(1,0) when moving to the next
                            # RPC service. An abortive close after a reply is normal.
                            if not replied:
                                raise
                            break
                        if data is None:
                            break
                        xid, kind, rpcvers, prog, version, proc = struct.unpack_from("!6I", data)
                        assert kind == 0 and rpcvers == 2
                        expected = {"portmap": (100000, 2), "mount": (100005, 3), "nfs": (100003, 3)}[name]
                        assert (prog, version) == expected, (name, prog, version)
                        with self.lock:
                            self.calls[(name, proc)] += 1
                        args = data[args_offset(data):]
                        result = self.reply(name, proc, args)
                        payload = u32(xid, 1, 0, 0, 0, 0) + result
                        sock.sendall(u32(0x80000000 | len(payload)) + payload)
                        replied = True
        except (ConnectionResetError, BrokenPipeError) as e:
            if not self.stopping.is_set():
                self.errors.append(repr(e))
        except BaseException as e:
            if not self.stopping.is_set():
                self.errors.append(repr(e))

    def reply(self, name, proc, args):
        if proc == 0:  # NULL
            return b""
        if name == "portmap" and proc == 3:  # PMAP GETPORT
            program, version, proto, _ = struct.unpack("!4I", args)
            assert version == 3 and proto == 6
            return u32(self.ports[{100005:"mount", 100003:"nfs"}[program]])
        if name == "mount" and proc == 1:  # MNT
            assert args == u32(8) + b"/fixture"
            handle = b"ff-test-root-001"
            assert len(handle) == 16
            return u32(0, len(handle)) + handle + u32(1, 1)
        if name == "nfs" and proc == 19:  # FSINFO
            return (u32(0, 0, 65536, 65536, 4096, 65536, 65536, 4096, 65536)
                    + u64(1 << 40) + u32(1, 0, 0))
        if name == "nfs" and proc == 1:  # GETATTR
            return (u32(0, 2, 0o755, 2, 65534, 65534)
                    + u64(4096, 4096) + u32(0, 0) + u64(1, 1)
                    + u32(1700000000, 0, 1700000000, 0, 1700000000, 0))
        if name == "nfs" and proc == 4:  # ACCESS
            return u32(0, 0, 0x3f)
        raise RuntimeError(f"Unexpected RPC: {name} procedure {proc}")

def load_lib(path):
    dll_path = Path(path).resolve()
    assert dll_path.is_file(), dll_path
    dll_dir = os.add_dll_directory(str(dll_path.parent)) if os.name == "nt" else None
    lib = ctypes.CDLL(str(dll_path))
    ctx = ctypes.c_void_p
    def bind(name, result, *args):
        f = getattr(lib, name)
        f.argtypes = args
        f.restype = result
    bind("nfs_init_context", ctx)
    bind("nfs_destroy_context", None, ctx)
    bind("nfs_get_error", ctypes.c_char_p, ctx)
    bind("nfs_set_version", ctypes.c_int, ctx, ctypes.c_int)
    for name in ("uid","gid","timeout","retrans","autoreconnect","auto_traverse_mounts","dircache","mountport","nfsport"):
        bind("nfs_set_" + name, None, ctx, ctypes.c_int)
    bind("nfs_mount", ctypes.c_int, ctx, ctypes.c_char_p, ctypes.c_char_p)
    bind("nfs_lstat64", ctypes.c_int, ctx, ctypes.c_char_p, ctypes.c_void_p)
    bind("nfs_access", ctypes.c_int, ctx, ctypes.c_char_p, ctypes.c_int)
    return lib, dll_dir

def test(lib, fixture, auto):
    before = fixture.calls.copy()
    ctx = None
    try:
        ctx = lib.nfs_init_context()
        assert ctx
        assert lib.nfs_set_version(ctx, 3) == 0
        for key, value in (("uid",65534),("gid",65534),("timeout",4000),("retrans",0),
                           ("autoreconnect",0),("auto_traverse_mounts",0),("dircache",0)):
            getattr(lib, "nfs_set_" + key)(ctx, value)
        if not auto:
            lib.nfs_set_mountport(ctx, fixture.ports["mount"])
            lib.nfs_set_nfsport(ctx, fixture.ports["nfs"])
        for name, call in [
            ("mount", lambda: lib.nfs_mount(ctx, b"127.0.0.1", b"/fixture")),
            ("lstat", lambda: lib.nfs_lstat64(ctx, b"/", ctypes.create_string_buffer(512))),
            ("access", lambda: lib.nfs_access(ctx, b"/", 5))
        ]:
            rc = call()
            if rc < 0:
                raise RuntimeError(f"{name}: {rc}: {lib.nfs_get_error(ctx)!r}; RPCs={fixture.calls}; server errors={fixture.errors}")
        calls = fixture.calls - before
        for key in [("mount",0),("mount",1),("nfs",0),("nfs",19),("nfs",1),("nfs",4)]:
            assert calls[key] >= 1, (key, calls)
        if auto:
            assert calls[("portmap",3)] == 2, calls
        assert not fixture.errors, fixture.errors
        print("PASS", "AUTO RPC" if auto else "DIRECT PORTS", dict(calls), flush=True)
    finally:
        if ctx:
            lib.nfs_destroy_context(ctx)

def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--library", required=True)
    parser.add_argument("--auto", action="store_true", help="Also test loopback portmapper on TCP/111")
    parser.add_argument("--repeat", type=int, default=3)
    args = parser.parse_args()
    lib, dll_dir = load_lib(args.library)
    try:
        for auto in ([False, True] if args.auto else [False]):
            fixture = Fixture(auto)
            try:
                for _ in range(args.repeat):
                    test(lib, fixture, auto)
            finally:
                fixture.close()
    finally:
        if dll_dir is not None:
            dll_dir.close()

if __name__ == "__main__":
    main()
