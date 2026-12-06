#include "../../include/ag_privacy_models.h"

typedef struct {
    int32_t (*open)(const uint8_t *, size_t, const uint8_t *, size_t, uint64_t *);
    int32_t (*detect)(uint64_t, const uint8_t *, size_t, ag_model_span *, size_t, size_t *);
    void (*close)(uint64_t);
} ag_go_api;

int ag_go_load(const char *path, ag_go_api *api);
int32_t ag_go_open(const ag_go_api *api, const uint8_t *person, size_t person_length,
                   const uint8_t *address, size_t address_length, uint64_t *handle);
int32_t ag_go_detect(const ag_go_api *api, uint64_t handle, const uint8_t *input,
                     size_t input_length, ag_model_span *output, size_t capacity, size_t *count);
void ag_go_close(const ag_go_api *api, uint64_t handle);
