/* Cadabra's shared core (Rust, core/). The Mac and Windows apps send events in and do what comes back.
 * Requests and answers are JSON strings; every answer goes back to cadabra_free_string.
 * An answer of the form {"error": "..."} means the request was not understood. See docs/rust-core.md. */
#ifndef CADABRA_CORE_H
#define CADABRA_CORE_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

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

/* The hotword decoder: SenseVoice's scores decoded with a bias toward the user's words. Built per word list from
 * {"words": [...], "pieces": [the model's tokens]} (NULL if not understood); decode answers the best answer's token
 * ids as JSON, or null when it spells no hotword (decode greedily then). logp: frames rows of vocabulary floats. */
typedef struct Hotwords CadabraHotwords;
CadabraHotwords *cadabra_hotwords_new(const char *request);
void cadabra_hotwords_free(CadabraHotwords *hotwords);
bool cadabra_hotwords_is_empty(const CadabraHotwords *hotwords);
char *cadabra_hotwords_decode(const CadabraHotwords *hotwords, const float *logp, size_t frames, size_t vocabulary, size_t blank);

/* A long recording, read in pieces and once more around each cut (core/src/pieces.rs). pieces: for count samples
 * at 16 kHz, [{"start", "end", "keepFrom", "keepTo"}], the pieces with the window around each cut between them:
 * read samples start..end; its own words are from keepFrom to keepTo seconds into them (null: to the end). ctc_times: when each of the tokens decoded from logp is said, seconds
 * into the piece (JSON list, or null). Then cadabra_text {"op": "stitch", "reads": [each piece as cadabra_pieces gave
 * it, plus "tokens" and "times"]} answers the whole recording's token ids. */
char *cadabra_pieces(const float *samples, size_t count);
char *cadabra_ctc_times(const float *logp, size_t frames, size_t vocabulary, size_t blank, const size_t *tokens, size_t count);

/* The word memory (core/src/memory.rs): the words the user corrected to, remembered by how they say them.
 * onnx_with_output: a model file with an inner tensor as one more output (the encoder output), for free_bytes.
 * memory: new from {"pieces": [...]}; load/save its bytes (load answers {"words": [[word, times]]}); handle
 * {"op": "words"} or {"op": "retain", "words": [...]}; apply answers {"tokens": [...], "hints": [{"heard", "word"}]}
 * for tokens decoded from logp (frames x vocabulary), with enc the encoder output (frames x dim).
 * study: the periodic report on the saved recordings. new from {"pieces", "words", "blank"}; add each recording,
 * oldest first ({"id", "reference", "edited"} with its scores and encoder output); run {"rejected": [...]} answers
 * the report; study_memory gives the memory it chose, as bytes for memory_load. */
uint8_t *cadabra_onnx_with_output(const uint8_t *model, size_t length, const char *name, size_t *out_length);
void cadabra_free_bytes(uint8_t *bytes, size_t length);
typedef struct WordMemory CadabraMemory;
CadabraMemory *cadabra_memory_new(const char *request);
void cadabra_memory_free(CadabraMemory *memory);
char *cadabra_memory_load(CadabraMemory *memory, const uint8_t *bytes, size_t length);
uint8_t *cadabra_memory_save(const CadabraMemory *memory, size_t *length);
char *cadabra_memory_handle(CadabraMemory *memory, const char *request);
char *cadabra_memory_apply(const CadabraMemory *memory, const float *logp, size_t frames, size_t vocabulary, size_t blank,
                           const float *enc, size_t dim, const size_t *tokens, size_t count);
typedef struct WordStudy CadabraStudy;
CadabraStudy *cadabra_study_new(const char *request);
void cadabra_study_free(CadabraStudy *study);
char *cadabra_study_add(CadabraStudy *study, const char *request, const float *logp, size_t frames, size_t vocabulary,
                        const float *enc, size_t dim);
char *cadabra_study_run(CadabraStudy *study, const char *request);
uint8_t *cadabra_study_memory(const CadabraStudy *study, size_t *length);

#ifdef __cplusplus
}
#endif

#endif
