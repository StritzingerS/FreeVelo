package io.github.stritzingers.freevelo.ble

import java.util.UUID

/**
 * Finds connections that are up but useless. Android reports them as a success, so without these checks a sensor
 * stays "ready" and silent until the app is restarted.
 *
 * Seen on 2026-12-24: while a second phone played videos to the same headphones, the radio was busy for three
 * minutes. The heart rate strap lost its connection and came back, but Android answered the search for its services
 * with "success" and an empty list. There was nothing to subscribe to and nobody asked again: no heart rate for the
 * rest of that ride and all of the next one.
 *
 * Only the decisions, without Android classes, so that they can be tested. Times are in ms, from a clock that stands
 * still while the phone sleeps (else a strap would look silent after every nap).
 */
internal class LinkCheck {
    /** Characteristics the app used on the last complete set-up. */
    private var known: Set<UUID> = emptySet()

    /** Lists in a row that had some, but not all of [known]. */
    private var incomplete = 0

    /**
     * A device that offers nothing but heart rate (and its battery). Trainers and power meters may have a heart rate
     * characteristic too, but only pass on a strap's values: they are silent without one.
     */
    private var isStrap = false

    /** Last sign of life of a strap: a heart rate, or the link coming up. */
    private var aliveMs = 0L

    /** Connections given up in a row because the strap stayed silent. */
    private var silentLinks = 0

    /** Set-ups in a row that did not find the services (the next one has to wait longer). */
    var failedSetUps = 0
        private set

    /** What is wrong with the [characteristics] Android found on the device, or null if it can be set up with them. */
    fun problem(characteristics: Set<UUID>): String? {
        val used = characteristics.filter { it in GattUuids.SUBSCRIBE }.toSet()
        val missing = characteristics.isNotEmpty() && !used.containsAll(known)
        if (missing) incomplete++
        val problem = when {
            characteristics.isEmpty() -> "No services found"
            // Believed in the end: a device can really have changed (firmware update). But not that a strap has no
            // heart rate any more.
            missing && (incomplete <= MAX_INCOMPLETE || isStrap && GattUuids.HEART_RATE_MEASUREMENT !in used) ->
                "Services missing"
            else -> null
        }
        if (problem != null) {
            failedSetUps++
            return problem
        }

        failedSetUps = 0
        incomplete = 0
        known = used
        if (GattUuids.HEART_RATE_MEASUREMENT in used && used.all { it in STRAP }) isStrap = true
        return null
    }

    /** The link came up: the strap gets time for the set-up. */
    fun onConnected(nowMs: Long) {
        aliveMs = nowMs
    }

    fun onHeartRate(nowMs: Long) {
        aliveMs = nowMs
        silentLinks = 0
    }

    /**
     * True if a strap is connected but has not sent a heart rate for too long; it should be connected again. If that
     * does not help, the next one waits twice as long (up to [MAX_SILENT_MS]): a strap that nobody wears is silent too,
     * and connecting takes radio time from the other sensors.
     */
    fun isSilent(nowMs: Long): Boolean {
        if (!isStrap || nowMs - aliveMs < minOf(MAX_SILENT_MS, SILENT_MS shl minOf(silentLinks, 2))) return false
        silentLinks++
        return true
    }

    companion object {
        private val STRAP = setOf(GattUuids.HEART_RATE_MEASUREMENT, GattUuids.BATTERY_LEVEL)

        /** A strap sends once a second; the set-up on a disturbed link took 15 s. */
        const val SILENT_MS = 30_000L
        const val MAX_SILENT_MS = 120_000L
        const val MAX_INCOMPLETE = 3
    }
}
