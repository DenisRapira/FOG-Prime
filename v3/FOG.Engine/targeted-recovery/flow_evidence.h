#ifndef FOG_TARGETED_FLOW_EVIDENCE_H
#define FOG_TARGETED_FLOW_EVIDENCE_H
#include "policy.h"

/* Do not call with a DNS-derived or rewritten record. The caller must pass
 * only the beginning of the original stream, with reassembly verified. */
uint32_t tr_apply_original_client_hello(tr_policy *p, tr_flow *f,
                                      const uint8_t *record, size_t length,
                                      bool unambiguous_original_stream, uint64_t now);
#endif
