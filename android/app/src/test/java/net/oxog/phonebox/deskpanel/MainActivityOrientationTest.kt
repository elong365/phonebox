package net.oxog.phonebox.deskpanel

import android.content.pm.ActivityInfo
import android.provider.Settings
import org.junit.Assert.assertEquals
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.Robolectric
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class MainActivityOrientationTest {
    @Test
    fun fixedOrientationWhenSystemAutoRotateIsOff() {
        val controller = Robolectric.buildActivity(MainActivity::class.java).setup()
        try {
            val activity = controller.get()
            Settings.System.putInt(activity.contentResolver, Settings.System.ACCELEROMETER_ROTATION, 0)

            activity.applyOrientation("portrait")
            assertEquals(ActivityInfo.SCREEN_ORIENTATION_PORTRAIT, activity.requestedOrientation)

            activity.applyOrientation("landscape")
            assertEquals(ActivityInfo.SCREEN_ORIENTATION_LANDSCAPE, activity.requestedOrientation)

            activity.applyOrientation("auto")
            assertEquals(ActivityInfo.SCREEN_ORIENTATION_UNSPECIFIED, activity.requestedOrientation)
        } finally {
            controller.pause().stop().destroy()
        }
    }

    @Test
    fun userVariantsWhenSystemAutoRotateIsOnAndUpdatedOnResume() {
        val controller = Robolectric.buildActivity(MainActivity::class.java).setup()
        try {
            val activity = controller.get()
            Settings.System.putInt(activity.contentResolver, Settings.System.ACCELEROMETER_ROTATION, 1)

            activity.applyOrientation("portrait")
            assertEquals(ActivityInfo.SCREEN_ORIENTATION_USER_PORTRAIT, activity.requestedOrientation)

            activity.applyOrientation("landscape")
            assertEquals(ActivityInfo.SCREEN_ORIENTATION_USER_LANDSCAPE, activity.requestedOrientation)

            activity.applyOrientation("auto")
            assertEquals(ActivityInfo.SCREEN_ORIENTATION_FULL_USER, activity.requestedOrientation)

            // Turning system auto-rotate off while away and returning drops back to the fixed variant.
            controller.pause()
            Settings.System.putInt(activity.contentResolver, Settings.System.ACCELEROMETER_ROTATION, 0)
            controller.resume()
            assertEquals(ActivityInfo.SCREEN_ORIENTATION_UNSPECIFIED, activity.requestedOrientation)
        } finally {
            controller.pause().stop().destroy()
        }
    }
}
