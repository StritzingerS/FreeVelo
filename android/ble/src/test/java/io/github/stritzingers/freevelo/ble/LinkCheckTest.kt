package io.github.stritzingers.freevelo.ble

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.UUID

class LinkCheckTest {
    private val deviceName = GattUuids.fromShort(0x2A00)
    private val strap = setOf(deviceName, GattUuids.BATTERY_LEVEL, GattUuids.HEART_RATE_MEASUREMENT)
    private val trainer = setOf(
        deviceName, GattUuids.TACX_FEC_RX, GattUuids.CYCLING_POWER_MEASUREMENT, GattUuids.HEART_RATE_MEASUREMENT,
    )

    private fun strapCheck() = LinkCheck().apply {
        assertNull(problem(strap))
        onConnected(0)
    }

    /** 2026-12-24, 09:46:29: "set up in 15.0 s (services 15.0 s, 0 services)", then no heart rate until the restart. */
    @Test
    fun emptyListIsNeverAccepted() {
        val check = strapCheck()
        repeat(50) { assertNotNull(check.problem(emptySet())) }
        assertEquals(50, check.failedSetUps)
        assertNull(check.problem(strap))
        assertEquals(0, check.failedSetUps)
    }

    @Test
    fun emptyListIsNotAcceptedOnTheFirstConnectionEither() {
        assertNotNull(LinkCheck().problem(emptySet()))
    }

    @Test
    fun strapWithoutHeartRateIsNeverAccepted() {
        val check = strapCheck()
        repeat(20) { assertNotNull(check.problem(strap - GattUuids.HEART_RATE_MEASUREMENT)) }
        assertNull(check.problem(strap))
    }

    @Test
    fun otherDevicesThatReallyChangedAreAcceptedInTheEnd() {
        val check = LinkCheck()
        assertNull(check.problem(trainer))
        val changed = trainer - GattUuids.CYCLING_POWER_MEASUREMENT
        repeat(LinkCheck.MAX_INCOMPLETE) { assertNotNull(check.problem(changed)) }
        assertNull(check.problem(changed))
        assertNull(check.problem(changed))
    }

    @Test
    fun emptyListsDoNotUseUpThePatienceForIncompleteOnes() {
        val check = LinkCheck()
        assertNull(check.problem(trainer))
        repeat(10) { assertNotNull(check.problem(emptySet())) }
        assertNotNull(check.problem(trainer - GattUuids.TACX_FEC_RX))
    }

    @Test
    fun characteristicsTheAppDoesNotUseMayComeAndGo() {
        val check = strapCheck()
        assertNull(check.problem(strap - deviceName))
        assertNull(check.problem(strap + UUID.randomUUID()))
    }

    @Test
    fun silentStrapIsConnectedAgainWithGrowingPauses() {
        val check = strapCheck()
        assertFalse(check.isSilent(29_999))
        assertTrue(check.isSilent(30_000))
        check.onConnected(35_000)
        assertFalse(check.isSilent(35_000 + 59_999))
        assertTrue(check.isSilent(35_000 + 60_000))
        repeat(3) {
            check.onConnected(200_000)
            assertFalse(check.isSilent(200_000 + 119_999))
            assertTrue(check.isSilent(200_000 + 120_000))
        }

        // It sends again: back to the short pause.
        check.onConnected(400_000)
        check.onHeartRate(410_000)
        assertFalse(check.isSilent(439_999))
        assertTrue(check.isSilent(440_000))
    }

    @Test
    fun strapThatSendsIsLeftAlone() {
        val check = strapCheck()
        for (second in 1..7200) {
            check.onHeartRate(second * 1000L)
            assertFalse(check.isSilent(second * 1000L + 900))
        }
    }

    /** Trainers and power meters pass on a heart rate only while they have a strap; a Click has none. */
    @Test
    fun otherDevicesMayBeSilentForever() {
        for (device in listOf(trainer, setOf(deviceName, GattUuids.BATTERY_LEVEL, GattUuids.ZWIFT_ASYNC))) {
            val check = LinkCheck()
            assertNull(check.problem(device))
            check.onConnected(0)
            assertFalse(check.isSilent(10_000_000))
        }
    }
}
