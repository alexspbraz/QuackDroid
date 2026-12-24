import android.content.Context;
import android.content.pm.ApplicationInfo;
import android.content.pm.PackageInfo;
import android.content.pm.PackageManager;
import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.drawable.Drawable;
import android.os.Looper;
import android.util.Base64;
import java.io.ByteArrayOutputStream;

/**
 * Prints "package TAB name TAB version TAB icon (a small PNG in Base64)" for the apps the user installed. Android has no command that does.
 * QuackDroid copies this to the device's temporary folder, runs it with app_process and removes it.
 * Rebuild AppNames.dex with build.ps1 after a change.
 */
public class AppNames {
    private static String clean(CharSequence text) {
        if (text == null) return "";
        String all = text.toString();
        // An app can give itself a name of any length.
        return all.substring(0, Math.min(all.length(), 200)).replace('\n', ' ').replace('\t', ' ');
    }

    /** Empty when it cannot be read: one broken app must not end the list. */
    private static String label(ApplicationInfo app, PackageManager packages) {
        try {
            return clean(app.loadLabel(packages));
        } catch (Throwable e) {
            return "";
        }
    }

    /** Empty when it cannot be drawn: the app is still listed. */
    private static String icon(ApplicationInfo app, PackageManager packages) {
        try {
            Drawable drawable = app.loadIcon(packages);
            Bitmap bitmap = Bitmap.createBitmap(72, 72, Bitmap.Config.ARGB_8888);
            drawable.setBounds(0, 0, 72, 72);
            drawable.draw(new Canvas(bitmap));
            ByteArrayOutputStream png = new ByteArrayOutputStream();
            bitmap.compress(Bitmap.CompressFormat.PNG, 100, png);
            bitmap.recycle();
            return Base64.encodeToString(png.toByteArray(), Base64.NO_WRAP);
        } catch (Throwable e) {
            return "";
        }
    }

    public static void main(String[] args) throws Exception {
        Looper.prepareMainLooper();
        Class<?> thread = Class.forName("android.app.ActivityThread");
        Object main = thread.getMethod("systemMain").invoke(null);
        PackageManager packages = ((Context) thread.getMethod("getSystemContext").invoke(main)).getPackageManager();
        // The PC waits 30 seconds for everything: on a slow device the last apps go without an icon, not all without a name.
        long end = System.nanoTime() + 15_000_000_000L;
        for (PackageInfo info : packages.getInstalledPackages(0)) {
            ApplicationInfo app = info.applicationInfo;
            if (app == null || (app.flags & ApplicationInfo.FLAG_SYSTEM) != 0) continue;
            System.out.println(info.packageName + "\t" + label(app, packages) + "\t" + clean(info.versionName) + "\t" + (System.nanoTime() < end ? icon(app, packages) : ""));
        }
        System.exit(0);
    }
}
