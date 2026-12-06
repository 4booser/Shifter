import { ExtensionStorage } from '@bacons/apple-targets';

import { WIDGET_GROUP, WIDGET_KEY, WidgetSnapshot } from '@/lib/widget';

/** The native half, kept apart from the contract. */

/** Takes the snapshot away, so the widget draws its empty state instead of somebody's figures. */
export function clearSnapshot(): void {
  try {
    new ExtensionStorage(WIDGET_GROUP).remove(WIDGET_KEY);

    ExtensionStorage.reloadWidget();
  } catch {
    // No widget on this platform, or nothing there.
  }
}

/** Hands it to the widget and asks it to redraw. */
export function publishSnapshot(snapshot: WidgetSnapshot): void {
  try {
    const storage = new ExtensionStorage(WIDGET_GROUP);

    storage.set(WIDGET_KEY, JSON.stringify(snapshot));

    ExtensionStorage.reloadWidget();
  } catch {
    // Nothing to report and nobody to report it to.
  }
}
