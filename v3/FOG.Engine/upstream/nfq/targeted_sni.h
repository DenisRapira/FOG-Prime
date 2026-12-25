#ifndef FOG_TARGETED_SNI_H
#define FOG_TARGETED_SNI_H
#include <stddef.h>
#include <stdint.h>

typedef enum {
    FOG_HELLO_INCOMPLETE,
    FOG_HELLO_INVALID,
    FOG_HELLO_OTHER,
    FOG_HELLO_DISCORD
} fog_hello_result;

/* A single original, outbound TLS record from the beginning of a TCP stream.
 * The caller must independently verify flow provenance and unambiguous assembly.
 * Never pass a cached hostname, altered payload or midstream bytes to qualify a flow. */
fog_hello_result fog_classify_discord_hello(const uint8_t *record, size_t length);
#endif
