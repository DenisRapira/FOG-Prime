#ifndef FOG_TARGETED_RUNTIME_H
#define FOG_TARGETED_RUNTIME_H
#include "conntrack.h"
#include "params.h"

#define FOG_GATEWAY_MULTISPLIT_1 1u
/* Packet owner only. Registry allocations remain alive until conntrack teardown. */
bool fog_targeted_init(void);
void fog_targeted_shutdown(void);
bool fog_targeted_enabled(void);
void fog_targeted_direction(bool outbound);
tr_policy *fog_targeted_policy(void);
struct desync_profile *fog_targeted_profile(unsigned id);
struct desync_profile *fog_targeted_select(t_ctrack *track, bool reverse,
    const struct tcphdr *tcp, const uint8_t *payload, size_t length,
    struct desync_profile *baseline, uint64_t now);
int fog_targeted_path_check(void);
bool fog_targeted_replay_test(struct rawpacket_tailhead *queue);
/* Only the explicit driver-free test entry enables this sink. */
extern bool fog_targeted_test_sink;
extern unsigned fog_targeted_test_sends;
#endif
