/* Built as libICE.so.6 and shipped inside the Helper. Avalonia's X11 backend loads libICE at start to talk to an X
   session manager, and many systems have no libICE. Answering 0 here makes Avalonia go on without one; libSM is
   then never loaded. No libc is linked, so one build serves glibc and musl alike. */
int IceAddConnectionWatch(void *watch, void *data) { return 0; }
void IceRemoveConnectionWatch(void *watch, void *data) { }
