/* Cadabra's shared core (Rust, core/). The Mac and Windows apps send events in and do what comes back.
 * Requests and answers are JSON strings; every answer goes back to cadabra_free_string.
 * An answer of the form {"error": "..."} means the request was not understood. See docs/rust-core.md. */
#ifndef CADABRA_CORE_H
#define CADABRA_CORE_H

#ifdef __cplusplus
extern "C" {
#endif

/* The core's version. Static: don't free it. */
const char *cadabra_core_version(void);

/* Frees an answer. NULL is fine. */
void cadabra_free_string(char *s);

/* The dictation keys: which press starts, finishes, latches or drops a recording. One per app, used from one
 * thread at a time. */
typedef struct Keys CadabraKeys;
CadabraKeys *cadabra_keys_new(void);
void cadabra_keys_free(CadabraKeys *keys);
/* {"event": {"type": "down", "mode": "dictate"}, "trigger": "auto", "now": 12.5}
 *   -> {"action": {"type": "arm"}, "phase": {"type": "arming", "mode": "dictate", "trigger": "auto", "pressedAt": 12.5}} */
char *cadabra_keys_handle(CadabraKeys *keys, const char *request);

/* A dictation's life, from the recording to the text in the field: each dictation keeps its own record, and
 * nothing is deleted from the field unless it shows the dictation's own words right before the caret. One per
 * app, used from one thread at a time. Events and actions: core/src/dictation.rs, Tests/dictation-scenarios.json. */
typedef struct Dictation CadabraDictations;
CadabraDictations *cadabra_dictations_new(void);
void cadabra_dictations_free(CadabraDictations *dictations);
/* {"event": {"type": "preview", "id": 1, "text": "...", "field": {"focus": "same", "before": "...", "selected": false}}, "now": 3.2}
 *   -> {"type": "edit", "backspaces": 1, "insert": "...", "last": false} */
char *cadabra_dictations_handle(CadabraDictations *dictations, const char *request);

/* Text logic, no state: how text sounds, what an edit changed, the text around the cursor. Ops and their cases:
 * core/src/ffi.rs (text_op), Tests/text-cases.json.
 * {"op": "fixes", "typed": "...", "edited": "..."} -> {"result": [["heard", "meant"]]} */
char *cadabra_text(const char *request);

#ifdef __cplusplus
}
#endif

#endif
