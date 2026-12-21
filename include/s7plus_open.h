/*
 * s7plus-open - client for S7-1500 / S7-1200 CPUs over S7CommPlus with TLS.
 * C interface of the native library (s7plus_open.dll / libs7plus_open.so / libs7plus_open.dylib).
 * LGPL-3.0-or-later, see LICENSE.
 *
 * Results: every function that returns char* returns a UTF-8 JSON document allocated by the library.
 * Release it with s7p_free(). Shape:
 *     {"ok":true,"result":...}
 *     {"ok":false,"error":"text","code":<driver error code>,"step":"tcp|initssl|tls|session|legitimation"|null}
 * All strings passed in are UTF-8 and may be NULL where noted. Handles are not shared between threads.
 */
#ifndef S7PLUS_OPEN_H
#define S7PLUS_OPEN_H

#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

#if defined(_WIN32)
#  define S7P_API __declspec(dllimport)
#else
#  define S7P_API
#endif

/* Error codes of the driver (field "code"). */
#define S7P_ERR_TCP_CONNECTION_TIMEOUT  0x00000002
#define S7P_ERR_TCP_CONNECTION_FAILED   0x00000003
#define S7P_ERR_TCP_DATA_RECEIVE        0x00000005
#define S7P_ERR_ISO_INVALID_PDU         0x00030000
#define S7P_ERR_OPENSSL                 0x03100000
#define S7P_ERR_TLS_NO_PEER_CERTIFICATE 0x03200000
#define S7P_ERR_TLS_CERTIFICATE_MISMATCH 0x03300000

typedef int64_t s7p_handle;

/* Memory and settings */
S7P_API void  s7p_free(char *json);
S7P_API char *s7p_version(void);
/* Folder searched first for libssl-3 / libcrypto-3 (default: environment variable S7PLUS_OPENSSL_DIR). */
S7P_API void  s7p_set_openssl_dir(const char *dir);
/* 1 = let the driver write diagnostics to stdout (default 0, or S7PLUS_DEBUG=1). */
S7P_API void  s7p_set_debug(int on);

/* TLS handshake only; result: {sha256, subject, issuer, not_before, not_after, self_signed, der_base64}.
   Check sha256 against TIA Portal once before you trust it. port 0 = 102, timeout_ms 0 = 5000. */
S7P_API char *s7p_certificate(const char *host, int port, int timeout_ms);

/* Client: s7p_open returns a handle > 0 (0 = empty host); s7p_close disconnects and releases it. */
S7P_API s7p_handle s7p_open(const char *host, int port, int timeout_ms);
/* cert_sha256: pinned fingerprint ("AA:BB:..." or hex). password / user: NULL unless the CPU protection
   requires them; the password is sent only after the certificate matched. result: true */
S7P_API char *s7p_connect(s7p_handle h, const char *cert_sha256, const char *password, const char *user);
S7P_API void  s7p_close(s7p_handle h);

/* Queries */
S7P_API char *s7p_cpu_state(s7p_handle h);        /* {mode: run|stop|unknown, raw, verified} */
S7P_API char *s7p_cycle_times(s7p_handle h);      /* {configured_max_ms, configured_min_ms, measured_max_ms, measured_min_ms, last_ms} */
/* [{type: DB|FB|FC|OB, number, name, language_code, code_changed, interface_changed, standard_access, rid}]
   max_number / max_ob_number: highest FB/FC and OB number searched (0 = 9999 / 999). */
S7P_API char *s7p_blocks(s7p_handle h, int max_number, int max_ob_number);
/* [{name, access, type, softdatatype, optimized_offset, standard_offset, standard_bit, read_only}] */
S7P_API char *s7p_browse(s7p_handle h);
/* names_json: JSON array of symbolic names or access sequences, e.g. ["MyDb.Counter","IArea.Start"].
   [{name, ok, type, value, text} | {name, ok:false, error, error_code}] */
S7P_API char *s7p_read(s7p_handle h, const char *names_json);
/* Writing is refused until it is switched on for the client (on = 1). There are no RUN/STOP or download functions. */
S7P_API char *s7p_allow_write(s7p_handle h, int on);
/* items_json: [{"name":"MyDb.Setpoint","value":12.5}, ...], names as s7p_browse returns them.
   [{name, ok} | {name, ok:false, error, error_code}] - error_code 0 = the value was not sent (unknown name, wrong type,
   out of range, read only for HMI). The program of the CPU is checked for changes before anything is sent.
   When the CPU does not confirm the request, the call fails and it is not known whether the values were taken over. */
S7P_API char *s7p_write(s7p_handle h, const char *items_json);
/* true when the program was changed and the addresses of these names (or of variables next to them) are no longer valid;
   s7p_refresh forgets them, the next s7p_browse / s7p_read / s7p_write browses again. */
S7P_API char *s7p_has_changed(s7p_handle h, const char *names_json);
S7P_API char *s7p_refresh(s7p_handle h);
/* Time to wait for the large answers of a browse (default 30000). The first read by name browses too. */
S7P_API char *s7p_set_browse_timeout(s7p_handle h, int timeout_ms);
/* ids_json: JSON array of attribute ids. [{id, ok, type, value, text} | {id, ok:false, error_code}] */
S7P_API char *s7p_read_attributes(s7p_handle h, uint32_t rid, const char *ids_json);
/* Active alarms with texts in the language (LCID, 0 = 1033 en-US). */
S7P_API char *s7p_alarms(s7p_handle h, int language_id);
/* {rid, line_comments_xml, block_comment_xml}; rid e.g. 0x8A0E0000 + DB number. */
S7P_API char *s7p_comments(s7p_handle h, uint32_t rid);

#ifdef __cplusplus
}
#endif

#endif /* S7PLUS_OPEN_H */
