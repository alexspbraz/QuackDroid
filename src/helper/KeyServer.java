import android.os.SystemClock;
import android.view.InputDevice;
import android.view.InputEvent;
import android.view.KeyCharacterMap;
import android.view.KeyEvent;
import java.io.BufferedReader;
import java.io.InputStreamReader;
import java.lang.reflect.Method;

/**
 * Presses keys for the remote control. "input keyevent" starts Android's runtime for every press, which takes a second on a TV.
 * This starts once, says "ready", then for each line of key codes presses them and says "ok" (or "no"). It ends when its input does.
 * Rebuild KeyServer.dex with build.ps1 after a change.
 */
public class KeyServer {
    public static void main(String[] args) throws Exception {
        Class<?> type;
        try {
            type = Class.forName("android.hardware.input.InputManagerGlobal");
        } catch (ClassNotFoundException e) {
            type = Class.forName("android.hardware.input.InputManager");
        }
        Object input = type.getMethod("getInstance").invoke(null);
        Method inject = type.getMethod("injectInputEvent", InputEvent.class, int.class);
        BufferedReader in = new BufferedReader(new InputStreamReader(System.in));
        say("ready");
        for (String line; (line = in.readLine()) != null; ) {
            boolean done = true;
            for (String code : line.trim().split(" ")) {
                long now = SystemClock.uptimeMillis();
                for (int action : new int[] { KeyEvent.ACTION_DOWN, KeyEvent.ACTION_UP }) {
                    KeyEvent key = new KeyEvent(now, now, action, Integer.parseInt(code), 0, 0, KeyCharacterMap.VIRTUAL_KEYBOARD, 0, 0, InputDevice.SOURCE_KEYBOARD);
                    // 2: wait until it has been handled, as "input" does.
                    done &= (Boolean) inject.invoke(input, key, 2);
                }
            }
            say(done ? "ok" : "no");
        }
    }

    private static void say(String word) {
        System.out.println(word);
        System.out.flush();
    }
}
