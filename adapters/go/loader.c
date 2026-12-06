#include <dlfcn.h>
#include "loader.h"

/* NativeAOT libraries cannot be unloaded, even after the last model closes. */
int ag_go_load(const char *path, ag_go_api *api) {
    void *library = dlopen(path, RTLD_NOW | RTLD_LOCAL);
    if (!library) return -1;
    uint32_t (*version)(void) = dlsym(library, "ag_model_abi_version");
    if (!version || version() != 1) return -2;
    api->open = dlsym(library, "ag_model_open");
    api->detect = dlsym(library, "ag_model_detect");
    api->close = dlsym(library, "ag_model_close");
    return api->open && api->detect && api->close ? 0 : -2;
}

int32_t ag_go_open(const ag_go_api *api, const uint8_t *person, size_t person_length,
                   const uint8_t *address, size_t address_length, uint64_t *handle) {
    return api->open(person, person_length, address, address_length, handle);
}

int32_t ag_go_detect(const ag_go_api *api, uint64_t handle, const uint8_t *input,
                     size_t input_length, ag_model_span *output, size_t capacity, size_t *count) {
    return api->detect(handle, input, input_length, output, capacity, count);
}

void ag_go_close(const ag_go_api *api, uint64_t handle) {
    api->close(handle);
}
