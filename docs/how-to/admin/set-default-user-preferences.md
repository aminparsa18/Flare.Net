# How to set default preferences for new users

Choose the theme, layout and time zone that people see the first time they open the dashboard, for example dark mode and UTC for everyone. Users can still change any of them for themselves.

## Set the defaults

1. Sign in as a global Admin and open **Settings > User defaults**.
2. Pick a value for each preference you want to set: theme, navigation, table density, content width, display time zone. Leave the others on **Built-in**.
3. Select **Save**.

A user picks up the change the next time they load a page. Each change is written to the audit log (`ui-defaults`).

## Who gets the defaults

- **Users who never changed their preferences** follow the defaults, including later changes to them.
- **Users who changed a preference** keep what they have. Appearance (theme, navigation, density, content width) and regional settings (time zone) count separately, so someone who picked their own theme still gets your default time zone.
- **Users from before Flare had this setting** keep their time zone, because older versions saved it on their first visit. They can change it under **Settings > Regional**.

To go back to the default look, a user selects **Reset to defaults** under **Settings > Appearance & layout**.

## Remove the defaults

Select **Clear all**. Users who were following the defaults go back to the built-in ones: the system theme, top navigation, comfortable density, full width and the browser's time zone.
