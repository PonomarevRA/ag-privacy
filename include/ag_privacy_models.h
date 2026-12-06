#ifndef AG_PRIVACY_MODELS_H
#define AG_PRIVACY_MODELS_H

#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

typedef struct {
    uint32_t kind;
    uint32_t start;
    uint32_t end;
} ag_model_span;

enum ag_model_kind { AG_MODEL_PERSON = 1, AG_MODEL_ADDRESS = 2 };
enum ag_model_status {
    AG_MODEL_OK = 0,
    AG_MODEL_BUFFER_TOO_SMALL = 1,
    AG_MODEL_INVALID_ARGUMENT = -1,
    AG_MODEL_INVALID_WEIGHTS = -2,
    AG_MODEL_CLOSED = -3,
    AG_MODEL_FAILED = -4
};

/* The shared library must remain loaded for the life of the process. */
uint32_t ag_model_abi_version(void);

/* Pass a zero length to omit a model. At least one is required. Caller keeps all buffers. */
int32_t ag_model_open(const uint8_t *person, size_t person_length,
                      const uint8_t *address, size_t address_length, uint64_t *handle);

/* Input is valid UTF-8 up to 262144 bytes. Buffer slots are caller-owned.
 * Read output only on OK. On BUFFER_TOO_SMALL, count is the required slot count.
 * Results are half-open UTF-8 byte intervals. PERSON results precede ADDRESS results.
 * Different classes can overlap. A concurrent close can reject a call with CLOSED.
 */
int32_t ag_model_detect(uint64_t handle, const uint8_t *input, size_t input_length,
                        ag_model_span *output, size_t capacity, size_t *count);

/* Release a model handle. This does not unload the shared library. */
void ag_model_close(uint64_t handle);

#ifdef __cplusplus
}
#endif
#endif
