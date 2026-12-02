package net.oxog.phonebox.deskpanel

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

/** Pairing with a PIN: what the phone proves and the link it builds from a computer found on the Wi-Fi. */
class PinPairingTest {
    private val fp = "a4a0c4f5e52df1451aecc8888a932e319f20a2aae3e132d9b2838b0d2f764bb3"

    // the same reference value as the agent's and the iOS app's tests
    @Test
    fun proofMatchesTheAgent() {
        assertEquals("f958c122bf8910ca23adcc9a13dfca333bd587d730bcf61d4cd7b7295ed0eb90", AgentLink.PairLink.proof("482913", fp))
        assertEquals(AgentLink.PairLink.proof("482913", fp), AgentLink.PairLink.proof("482913", fp.uppercase()))
    }

    @Test
    fun buildsALinkFromTheAnnouncement() {
        val txt = mapOf("v" to "1", "pc" to "Shirins-MacBook-Pro-2", "fp" to fp.uppercase(), "port" to "8776", "h" to "192.168.112.233,100.109.166.44,8.8.8.8")
        val link = AgentLink.PairLink.fromDiscovery(txt, "482913")!!
        assertEquals("Shirins-MacBook-Pro-2", link.pc)
        assertEquals(fp, link.fingerprint)
        assertEquals(8776, link.port)
        assertEquals(listOf("192.168.112.233", "100.109.166.44"), link.hosts)
        assertEquals("482913", link.pin)
        assertEquals("A4A0 C4F5", link.check)
    }

    @Test
    fun refusesABadPinOrAnnouncement() {
        val txt = mapOf("v" to "1", "pc" to "PC", "fp" to fp, "port" to "8776", "h" to "10.0.0.5")
        assertNull(AgentLink.PairLink.fromDiscovery(txt, "12345"))
        assertNull(AgentLink.PairLink.fromDiscovery(txt, "12a456"))
        assertNull(AgentLink.PairLink.fromDiscovery(txt + ("h" to "8.8.8.8"), "123456"))
        assertNull(AgentLink.PairLink.fromDiscovery(txt + ("fp" to "nope"), "123456"))
    }
}
