# Backport libnfs upstream c16350fe81b792c16d5ba5cbf7c1a5cfb9f95719 (PR #592).
# LGPL-2.1-or-later; upstream author and co-author credited in NETWORK-NOTICES.
# Apply only to the exact reviewed libnfs 6.0.2 socket.c. Repeated configure is safe.
set(_socket "${LIBNFS_SOURCE_DIR}/lib/socket.c")
set(_original "e2397170129dc0f3e160b891bdcd750d09ab1c69668b3032cdb280c995d8b336")
set(_patched "89245948651746cca931f154d03ca9888227acc95ca2248cffa1a1c54304f20b")
file(SHA256 "${_socket}" _digest)
if(_digest STREQUAL _original)
  file(READ "${_socket}" _source)
  set(_before [=[	}

        while (1){
                if (rpc->inpos == 0) {
                        switch (rpc->state) {
                        case READ_RM:
]=])
  set(_after [=[	}

        while (1){
                /*
                 * A reply callback may disconnect the current endpoint and
                 * start a new asynchronous connection. For example, the
                 * portmapper callback replaces the connected portmapper
                 * socket with a mountd socket that is still connecting.
                 * Leave the read loop and let poll() finish that connection
                 * before attempting to read from the replacement socket.
                 */
                if (!rpc->is_server_context && !rpc->is_connected) {
                        return 0;
                }

                if (rpc->inpos == 0) {
                        switch (rpc->state) {
                        case READ_RM:
]=])
  string(REPLACE "${_before}" "${_after}" _source "${_source}")
  string(SHA256 _result "${_source}")
  if(NOT _result STREQUAL _patched)
    message(FATAL_ERROR "libnfs PR #592 backport checksum mismatch")
  endif()
  file(WRITE "${_socket}" "${_source}")
  message(STATUS "Applied libnfs PR #592 transport fix")
elseif(_digest STREQUAL _patched)
  message(STATUS "libnfs PR #592 transport fix already applied")
else()
  message(FATAL_ERROR "Unexpected libnfs socket.c; review/rebase PR #592 backport")
endif()

# Backport upstream 74822b406fb8ae87a4330cb89f8047a120534c41.
# A soft RPC (retrans=0) must retain its minor timeout; otherwise the
# periodic timeout scanner can expire an unanswered request immediately.
set(_pdu "${LIBNFS_SOURCE_DIR}/lib/pdu.c")
set(_pdu_original "bcd41153bfd295c600665ae0a8bd9c5f1a54d44cb83bbcaa2fa048b6d133d9e5")
set(_pdu_patched "66665b138549ad9def93247f37d4e19d2f5949a041d2efc875d3f8691b8b8281")
file(SHA256 "${_pdu}" _digest)
if(_digest STREQUAL _pdu_original)
  file(READ "${_pdu}" _source)
  set(_before [=[		pdu->timeout += 1000;
#endif
	}
}

int rpc_queue_pdu]=])
  set(_after [=[		pdu->timeout += 1000;
#endif
                /* Never less than pdu->timeout */
                if (pdu->major_timeout < pdu->timeout) {
                        pdu->major_timeout = pdu->timeout;
                }
        }
}

int rpc_queue_pdu]=])
  string(REPLACE "${_before}" "${_after}" _source "${_source}")
  string(SHA256 _result "${_source}")
  if(NOT _result STREQUAL _pdu_patched)
    message(FATAL_ERROR "libnfs soft timeout backport checksum mismatch")
  endif()
  file(WRITE "${_pdu}" "${_source}")
  message(STATUS "Applied libnfs soft timeout fix (74822b4)")
elseif(_digest STREQUAL _pdu_patched)
  message(STATUS "libnfs soft timeout fix already applied")
else()
  message(FATAL_ERROR "Unexpected libnfs pdu.c; review/rebase soft timeout backport")
endif()
