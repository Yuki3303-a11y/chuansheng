package io.github.chuansheng.companion

/** Linearizes permission changes with the final external side effect. Never hold a socket-write lock here. */
class AuthorizationGate {
    private var epoch=0L
    @Synchronized fun generation()=epoch
    @Synchronized fun change(action: () -> Unit) { epoch++; action() }
    @Synchronized fun <T> commit(expected: Long, authorized: () -> Boolean, action: () -> T): T? =
        if (epoch==expected && authorized()) action() else null
}
