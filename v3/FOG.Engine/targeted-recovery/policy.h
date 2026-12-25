#ifndef FOG_TARGETED_POLICY_H
#define FOG_TARGETED_POLICY_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#define TR_MAX_TTL_MS UINT64_C(60000)
#define TR_MAX_ADMISSIONS 32u

/* Single-owner state machine. IDs refer to validated, retained configurations.
 * Packet evidence, private control and profile resolution live in adapters. */
typedef struct {
    uint64_t generation, deadline, last_now;
    uint32_t committed, candidate, remaining;
    bool trial;
} tr_policy;

typedef struct {
    bool initialized, pending, selected;
    uint64_t generation;
    uint32_t offered_profile, decision;
    const void *original_dp;
} tr_flow;

typedef enum {
    TR_INCOMPLETE, TR_VALID_TLS_SNI, TR_INVALID, TR_AMBIGUOUS,
    TR_IP_INFERRED, TR_NOT_TLS
} tr_evidence;

void tr_init(tr_policy *p);
bool tr_stage(tr_policy *p, uint64_t expected_generation, uint32_t profile_id,
              uint64_t now_ms, uint64_t ttl_ms, uint32_t max_admissions);
bool tr_commit(tr_policy *p, uint64_t generation, uint64_t now_ms);
bool tr_rollback(tr_policy *p, uint64_t generation, uint64_t now_ms);
/* Revoke all future admission only if generation is still current, including
 * just-committed selections. Stale requests are rejected without mutation. */
bool tr_revoke(tr_policy *p, uint64_t generation);
/* Serialized topology event: clear both trial and committed admission.
 * No clock dependency; classified flows remain immutable. */
void tr_invalidate_network(tr_policy *p);
bool tr_tick(tr_policy *p, uint64_t now_ms);
/* Call exactly at first observation; a zero-initialized object is one lifetime.
 * Pure outbound TCP SYN (no ACK/RST/FIN/data) is the only eligible birth.
 * Repeated calls cannot recapture the generation. */
void tr_observe(tr_policy *p, tr_flow *f, uint8_t ip_protocol,
                bool outbound, uint8_t tcp_flags, size_t payload_len,
                const void *original_dp, uint32_t original_id, uint64_t now_ms);
uint32_t tr_classify(tr_policy *p, tr_flow *f, tr_evidence evidence,
                     const unsigned char *sni, size_t sni_len, uint64_t now_ms);
#endif
