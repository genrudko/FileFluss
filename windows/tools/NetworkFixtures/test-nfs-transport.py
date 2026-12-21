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
import time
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
        self.next_getattr_delay = 0.0
        self.drop_next_getattr = False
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
                    sock.settimeout(15)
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
                        if result is None:
                            continue  # intentionally unanswered RPC, keep TCP connected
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
            with self.lock:
                delay = self.next_getattr_delay
                drop = self.drop_next_getattr
                self.next_getattr_delay = 0.0
                self.drop_next_getattr = False
            if drop:
                return None
            if delay:
                time.sleep(delay)
            return (u32(0, 2, 0o755, 2, 65534, 65534)
                    + u64(4096, 4096) + u32(0, 0) + u64(1, 1)
                    + u32(1700000000, 0, 1700000000, 0, 1700000000, 0))
        if name == "nfs" and proc == 18:  # FSSTAT
            return u32(0,0) + u64(128 << 20,32 << 20,24 << 20,1000,800,700) + u32(0)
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

def soft_timeout_regression(lib):
    """retrans=0 must not turn a major timeout into an immediate deadline."""
    fixture = Fixture(False)
    ctx = None
    try:
        ctx = lib.nfs_init_context()
        assert ctx and lib.nfs_set_version(ctx, 3) == 0
        for key, value in (("uid",65534),("gid",65534),("timeout",8000),("retrans",0),
                           ("autoreconnect",0),("auto_traverse_mounts",0),("dircache",0)):
            getattr(lib, "nfs_set_" + key)(ctx, value)
        lib.nfs_set_mountport(ctx, fixture.ports["mount"])
        lib.nfs_set_nfsport(ctx, fixture.ports["nfs"])
        rc = lib.nfs_mount(ctx, b"127.0.0.1", b"/fixture")
        assert rc == 0, (rc, lib.nfs_get_error(ctx))
        # Cross the periodic timeout scan even on the coarse Windows clock,
        # while remaining well inside the configured eight-second timeout.
        with fixture.lock:
            fixture.next_getattr_delay = 2.8
        started = time.monotonic()
        rc = lib.nfs_lstat64(ctx, b"/", ctypes.create_string_buffer(512))
        elapsed = time.monotonic() - started
        print("SOFT DELAYED GETATTR", rc, round(elapsed, 3), repr(lib.nfs_get_error(ctx)) if rc < 0 else "", flush=True)
        assert rc == 0 and 2.6 <= elapsed < 8, (rc, elapsed, lib.nfs_get_error(ctx))
        assert not fixture.errors, fixture.errors
        # A genuinely unanswered request must still fail at the configured
        # deadline, not hang indefinitely and not be replayed automatically.
        with fixture.lock:
            fixture.drop_next_getattr = True
            before = fixture.calls[("nfs",1)]
        started = time.monotonic()
        rc = lib.nfs_lstat64(ctx, b"/", ctypes.create_string_buffer(512))
        elapsed = time.monotonic() - started
        print("SOFT UNANSWERED GETATTR", rc, round(elapsed, 3), flush=True)
        assert rc == -4 and 7.8 <= elapsed < 12.5, (rc, elapsed, lib.nfs_get_error(ctx))
        assert fixture.calls[("nfs",1)] == before + 1, fixture.calls
        assert not fixture.errors, fixture.errors
        print("PASS bounded soft timeout", flush=True)
    finally:
        if ctx:
            lib.nfs_destroy_context(ctx)
        fixture.close()

def capacity_shim_regression(shim_path, fixture):
    """Check actual packaged ABI returns server total and caller-available space."""
    shim = ctypes.CDLL(str(Path(shim_path).resolve()))
    ctx = ctypes.c_void_p
    shim.ff_nfs_connect_ex.argtypes = [ctypes.c_char_p,ctypes.c_char_p,ctypes.c_int,ctypes.c_int,ctypes.c_int,ctypes.POINTER(ctx),ctypes.c_void_p,ctypes.c_uint32]
    shim.ff_nfs_connect_ex.restype = ctypes.c_int
    shim.ff_nfs_disconnect.argtypes = [ctx]
    shim.ff_nfs_disconnect.restype = None
    shim.ff_nfs_capacity.argtypes = [ctx,ctypes.c_char_p,ctypes.POINTER(ctypes.c_uint64),ctypes.POINTER(ctypes.c_uint64)]
    shim.ff_nfs_capacity.restype = ctypes.c_int
    shim.ff_nfs_space.argtypes = [ctx,ctypes.c_char_p,ctypes.POINTER(ctypes.c_uint64)]
    shim.ff_nfs_space.restype = ctypes.c_int
    handle = ctx()
    try:
        error = ctypes.create_string_buffer(2048)
        rc = shim.ff_nfs_connect_ex(b"127.0.0.1",b"/fixture",3,65534,65534,ctypes.byref(handle),error,len(error))
        assert rc == 0 and handle.value, (rc,error.value,fixture.errors)
        available,total=ctypes.c_uint64(),ctypes.c_uint64()
        rc=shim.ff_nfs_capacity(handle,b"/",ctypes.byref(available),ctypes.byref(total))
        assert rc == 0 and available.value == 24 << 20 and total.value == 128 << 20, (rc,available.value,total.value)
        rc=shim.ff_nfs_space(handle,b"/",ctypes.byref(available))
        assert rc == 0 and available.value == 24 << 20, (rc,available.value)
        assert not fixture.errors, fixture.errors
        print("PASS native capacity ABI", available.value,total.value,flush=True)
    finally:
        if handle.value:
            shim.ff_nfs_disconnect(handle)

def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--library", required=True)
    parser.add_argument("--auto", action="store_true", help="Also test loopback portmapper on TCP/111")
    parser.add_argument("--repeat", type=int, default=3)
    parser.add_argument("--soft-timeout-regression", action="store_true")
    parser.add_argument("--capacity-shim")
    args = parser.parse_args()
    lib, dll_dir = load_lib(args.library)
    try:
        if args.soft_timeout_regression:
            soft_timeout_regression(lib)
        for auto in ([False, True] if args.auto or args.capacity_shim else [False]):
            fixture = Fixture(auto)
            try:
                if auto and args.capacity_shim:
                    capacity_shim_regression(args.capacity_shim, fixture)
                for _ in range(args.repeat):
                    test(lib, fixture, auto)
            finally:
                fixture.close()
    finally:
        if dll_dir is not None:
            dll_dir.close()

if __name__ == "__main__":
    main()
