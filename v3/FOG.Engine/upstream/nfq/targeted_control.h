#ifndef FOG_TARGETED_CONTROL_H
#define FOG_TARGETED_CONTROL_H
#ifdef __CYGWIN__
#include <stdbool.h>
/* Explicit, local, driver-free test entry point. Production capture does not
 * call this function. Returns before service or packet initialization. */
int fog_targeted_control_check(void);
int fog_targeted_control_host_check(void);
bool fog_targeted_control_prepare(void);
bool fog_targeted_control_start(void);
void fog_targeted_control_poll(void);
void fog_targeted_control_close(void);
#endif
#endif
