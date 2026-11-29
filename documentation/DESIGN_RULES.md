# ModIt — Shared UI/UX Design Rules

> **This document is the design authority for ModIt's user interface.** Read it before creating or changing any
> screen, and check your work against the [design review checklist](#22-the-design-review-checklist) before calling
> a UI feature done.

## Purpose

These are the mandatory shared design rules for all development of ModIt.

ModIt is a universal game mod manager, but for the foreseeable future we are concentrating on perfecting the
management experience for three games:

- R.E.P.O.
- The Elder Scrolls V: Skyrim.
- Minecraft Java Edition.

Every developer contributing to ModIt must follow these design rules when creating, modifying, or expanding any part
of the application's user interface.

These rules exist to ensure that the application remains cohesive, polished, intuitive, readable, and easy to use,
regardless of which developer implements a feature.

The application should feel like one unified product, not a collection of independently designed pages.

## 1. Core design philosophy

ModIt must be:

- Clean.
- Sleek.
- Modern.
- Readable.
- Intuitive.
- Uncluttered.
- Consistent.
- Efficient.
- Visually appealing.
- Easy to navigate.

The user should never feel overwhelmed by the amount of information presented on screen.

The fundamental rule:

> **Show the user what they need right now. Do not show them everything the application knows at once.**

Every element displayed on screen must serve a purpose.

If a button, label, card, border, paragraph, icon, status indicator, or section does not meaningfully improve
usability, reconsider whether it belongs.

Do not add UI elements simply because the underlying functionality exists.

## 2. One application, one design language

ModIt must maintain a unified visual identity.

R.E.P.O., Skyrim, and Minecraft may have substantially different management interfaces, but they must still feel like
parts of the same application.

All games must share the same fundamental:

- Typography system.
- Color palette.
- Spacing system.
- Iconography standards.
- Button styles.
- Navigation principles.
- Interaction conventions.
- Animation principles.
- Accessibility standards.
- Layout principles.

Game-specific interfaces may differ in structure, information density, specialized controls, and functionality.

They must not become visually unrelated applications.

Game-specific customization is encouraged.

Inconsistent design is not.

## 3. Clutter is not acceptable

Do not allow the UI to become cluttered as functionality grows.

Avoid:

- Too many cards.
- Too many borders.
- Excessive labels.
- Excessive buttons.
- Too many simultaneous sections.
- Repeated information.
- Tiny text.
- Excessive technical details on primary screens.
- Unnecessary descriptions.
- Excessive tooltips.
- Redundant navigation.
- Large numbers of status badges.
- Unnecessary dropdowns.
- Overly complicated layouts.
- Giant empty spaces caused by poorly organized layouts.
- Excessive nested containers.

Do not solve clutter by simply shrinking everything.

Instead, reorganize the information.

Use:

- Dedicated detail screens.
- Expandable sections.
- Secondary navigation.
- Contextual menus.
- Search.
- Filtering.
- Appropriate grouping.
- Progressive disclosure.

Advanced information should remain accessible without permanently occupying the primary interface.

## 4. Visual hierarchy

Every screen must have an obvious visual hierarchy.

The user should immediately understand:

1. Which section of ModIt they are in.
2. Which game they are managing, if applicable.
3. What the primary purpose of the screen is.
4. What the most important action is.
5. Where secondary actions and information can be found.

### Hierarchy standards

- Page titles must be clearly identifiable.
- Section headings must be distinguishable from body text.
- Primary actions must be easy to identify.
- Secondary actions must not compete with primary actions.
- Metadata must remain secondary.
- Status information must be clear but restrained.
- Descriptions must not overpower the actual content.

Do not make every element visually important.

If everything is emphasized, nothing is emphasized.

## 5. Typography and readability

Text must remain comfortably readable.

Do not sacrifice readability to fit more information on the screen.

### Typography standards

- Use a consistent font system.
- Maintain clear size hierarchy.
- Use readable body text.
- Use appropriate line spacing.
- Avoid excessively small labels.
- Avoid unnecessary uppercase text.
- Avoid excessive bolding.
- Avoid excessive text truncation.
- Ensure sufficient contrast.

Secondary information may be smaller than primary information, but it must still be readable.

Descriptions, permissions, file names, installation details, and status messages must not be rendered so small that
users need to zoom or strain to read them.

Readability takes priority over density.

When information does not fit comfortably, reorganize the layout rather than compressing the text.

## 6. Spacing and layout

Establish and consistently follow a spacing system.

Do not use arbitrary spacing throughout the application.

All pages should feel intentionally laid out.

### Layout rules

- Maintain consistent page margins.
- Maintain consistent component spacing.
- Maintain consistent padding.
- Align related elements.
- Avoid overcrowding.
- Avoid unnecessarily large gaps.
- Use whitespace intentionally.
- Avoid excessively wide text blocks.
- Keep important controls within comfortable reach.
- Ensure layouts adapt to different window sizes.

The application should not look as though elements were placed wherever there was available space.

### Whitespace

Whitespace is important.

However, whitespace must be intentional.

Do not leave enormous empty regions simply because a page has few features.

Do not fill empty space with unnecessary widgets, cards, or text.

The goal is balance, not maximum density or minimum density.

## 7. Color and surfaces

ModIt should use a refined dark theme as its primary design direction.

The color system must remain consistent throughout the application.

### Color rules

- Use dark charcoal rather than excessive pure black.
- Use restrained accent colors.
- Maintain sufficient contrast.
- Use colors consistently.
- Avoid excessive bright colors.
- Avoid unnecessary gradients.
- Avoid colorful borders around every component.
- Avoid color being the sole indicator of meaning.

### Color semantics

Colors should have consistent meaning.

For example:

- Neutral colors for ordinary UI elements.
- Blue or another restrained accent for primary interactions.
- Green for successful operations.
- Amber for warnings.
- Red for failures or destructive actions.

Do not use success, warning, and error colors decoratively.

### Surface hierarchy

Use different surface tones to establish hierarchy.

Do not outline every component.

Prefer subtle surface contrast, appropriate spacing, and typography to excessive borders.

## 8. Cards and containers

Cards should be used selectively.

Do not put every piece of information inside its own rectangular container.

Cards should primarily be used when they help users:

- Identify an item.
- Compare items.
- Group related information.
- Interact with a distinct object.
- Understand a particular state.

### Card rules

- Consistent padding.
- Consistent corner radius.
- Appropriate surface contrast.
- Minimal unnecessary borders.
- Clear hierarchy.
- No excessive metadata.
- No unnecessary nested cards.

Avoid cards within cards within cards.

If a page consists of dozens of boxes, reconsider the layout.

## 9. Buttons and interactive elements

Buttons must be consistent throughout ModIt.

### Primary buttons

Use primary buttons for the most important action in a particular context.

Examples:

- Install.
- Import.
- Apply.
- Save.
- Launch.

Do not make every button a primary button.

### Secondary buttons

Use secondary buttons for supporting actions.

Examples:

- View details.
- Compare.
- Configure.
- Browse.

### Destructive actions

Clearly distinguish destructive actions.

Examples:

- Delete.
- Uninstall.
- Remove profile.

Destructive actions must not be visually indistinguishable from ordinary actions.

### Button rules

- Use consistent sizes.
- Use consistent padding.
- Use consistent typography.
- Use consistent icon placement.
- Avoid unnecessary button duplication.
- Avoid excessive button rows.
- Avoid placing too many actions directly on a card.

When a card has several secondary actions, consider a contextual menu or dedicated detail view.

## 10. Iconography

Use a consistent icon system.

Icons must be:

- Consistent in style.
- Consistent in sizing.
- Clear.
- Recognizable.
- Appropriate for their purpose.

Do not mix unrelated icon styles.

Avoid icons that require the user to guess their meaning.

Icons should support text, not replace text when their meaning is unclear.

Avoid decorative icons that do not contribute to usability.

## 11. Navigation

ModIt must have a consistent global navigation system.

The global navigation should provide access to:

- Home.
- My Games.
- Modlists.
- Downloads.
- Plugins.
- Community.
- Settings.

Navigation must be predictable.

Users must not have to relearn the navigation system when switching between games.

### Navigation rules

- Clearly indicate the active section.
- Maintain consistent placement.
- Use recognizable icons.
- Use readable labels.
- Avoid unnecessary navigation depth.
- Avoid redundant navigation elements.
- Avoid excessive submenus.
- Preserve navigation context when practical.

The sidebar may be collapsible if the implementation maintains usability.

## 12. Game-specific interfaces

The game management environment is allowed and encouraged to change depending on the selected game.

Do not force R.E.P.O., Skyrim, and Minecraft into identical management screens.

Their interfaces should be designed around the needs of their respective modding ecosystems.

However, the same design principles must apply.

### R.E.P.O.

The R.E.P.O. management environment should prioritize simplicity and clarity.

Avoid overwhelming users with unnecessary technical information.

Prioritize:

- Installed mods.
- Mod management.
- Dependencies.
- Profiles.
- Configuration.
- Compatibility information.
- Installation and removal.

The interface should be approachable.

### Skyrim

Skyrim requires a more advanced management environment.

Its interface may be more information-dense because its modding ecosystem requires more advanced tools.

However, increased functionality must not justify clutter.

Prioritize:

- Load order.
- Mod conflicts.
- Plugin management.
- File priorities.
- Script extenders.
- Configuration.
- Diagnostics.

Advanced functionality should be well organized.

Do not hide necessary functionality simply to make the UI look minimalistic.

### Minecraft

Minecraft should use an instance-oriented management experience.

Prioritize:

- Instances.
- Minecraft versions.
- Modloaders.
- Mods.
- Resource packs.
- Shader packs.
- Datapacks.
- Configurations.

Keep instance management clear and intuitive.

Do not force Minecraft's management environment to resemble Skyrim's load-order interface.

## 13. Information density

Information density must be appropriate to the game and the screen.

R.E.P.O. may require less visible technical information than Skyrim.

Skyrim may require more detailed information to remain useful.

Minecraft may require a mixture of instance-level and individual-mod information.

### Rules

- Never assume that more information is better.
- Never assume that less information is always better.
- Prioritize information according to the user's task.
- Separate advanced information from primary information.
- Use expandable details when appropriate.
- Avoid permanently displaying unnecessary technical metadata.

The goal is to make complex systems understandable without removing their functionality.

## 14. Progressive disclosure

Use progressive disclosure throughout ModIt.

Do not expose every setting, permission, diagnostic, file path, configuration option, and advanced control immediately.

Primary screens should show the most relevant information.

Secondary screens, expandable panels, tabs, and contextual menus should provide additional details when needed.

### Examples

- Plugin cards should not display every permission and activity log entry permanently.
- Mod cards should not permanently display every technical metadata field.
- Downloads should not display unnecessary technical information when a download is not active.
- Settings should not be presented as one enormous page.

Advanced users must still be able to access advanced functionality.

Progressive disclosure is intended to organize information, not eliminate functionality.

## 15. Empty states

Empty states must be intentionally designed.

Do not leave empty pages looking broken or unfinished.

Examples:

- No games detected.
- No mods installed.
- No modlists created.
- No downloads active.
- No plugins installed.
- No community content available.

Each empty state should:

- Clearly explain what the user is looking at.
- Provide useful next steps.
- Avoid excessive text.
- Avoid unnecessary illustrations.
- Avoid excessive buttons.

Do not create empty states that occupy enormous portions of the screen with unnecessary text.

## 16. Loading, errors, and status indicators

Status information must be clear and consistent.

Use appropriate indicators for:

- Loading.
- Installing.
- Downloading.
- Updating.
- Verifying.
- Completed.
- Failed.
- Disabled.
- Warning.
- Compatibility issues.

### Rules

- Avoid excessive status badges.
- Avoid repeating status information.
- Avoid unnecessary animations.
- Do not display technical errors without context.
- Make error messages understandable.
- Provide relevant actions when appropriate.
- Avoid presenting every background operation as a notification.

Notifications should be useful, not noisy.

## 17. Settings and advanced information

Settings must be organized.

Avoid placing all settings in one enormous interface.

Use clear categories.

Advanced settings should be separated from ordinary settings.

Technical information should be accessible without dominating the primary experience.

When a setting could cause unexpected behavior, provide an appropriate explanation.

Do not use excessive explanatory paragraphs.

Prefer concise, understandable explanations.

## 18. Responsive design

ModIt must remain usable at different window sizes.

Do not design exclusively for one screenshot resolution.

### Rules

- Prevent unnecessary horizontal scrolling.
- Avoid layouts that break when resized.
- Maintain readable text.
- Maintain usable buttons.
- Adapt layouts appropriately.
- Reorganize content when space becomes limited.
- Avoid simply shrinking every element.
- Maintain a functional sidebar.
- Ensure dialogs and panels remain usable.

Responsive design should preserve usability rather than merely fitting everything into a smaller window.

## 19. Animations and visual effects

Animations must be subtle and purposeful.

Use animations only when they improve:

- Navigation.
- Feedback.
- Transitions.
- Interaction clarity.

Avoid:

- Excessive animations.
- Distracting movement.
- Unnecessary transitions.
- Heavy visual effects.
- Animations that delay interaction.

The UI must feel fast.

Animation must never become more important than responsiveness.

## 20. Accessibility

Accessibility must be considered throughout development.

Maintain:

- Readable contrast.
- Keyboard navigation.
- Visible focus states.
- Appropriate control sizes.
- Readable text.
- Consistent interactions.
- Clear error messages.

Do not rely exclusively on color to communicate status.

Avoid unnecessary complexity in interactive controls.

## 21. Design consistency during development

These rules apply to every new feature and every UI modification.

Before adding a new component, ask:

1. Does this component follow the existing design system?
2. Is it necessary?
3. Is it displaying information the user actually needs?
4. Is it readable?
5. Does it introduce unnecessary clutter?
6. Is its spacing consistent?
7. Does it use existing components where appropriate?
8. Does it visually fit the rest of ModIt?
9. Is there a simpler way to present the same information?
10. Does it preserve the distinction between primary and secondary information?

Do not introduce a new visual style simply because a new feature is being developed.

Do not create one-off styling without a legitimate reason.

Prefer reusable components and established design patterns.

If a new design pattern is genuinely necessary, it should be evaluated for consistency with the overall application.

## 22. The design review checklist

Before considering any UI feature complete, evaluate it against the following standards.

- [ ] The interface is clean.
- [ ] The interface is readable.
- [ ] The interface is intuitive.
- [ ] The interface is not cluttered.
- [ ] Spacing is consistent.
- [ ] Typography is consistent.
- [ ] Colors follow the design system.
- [ ] Interactive elements follow established patterns.
- [ ] Primary actions are obvious.
- [ ] Secondary information is appropriately organized.
- [ ] Advanced information is accessible without cluttering the primary screen.
- [ ] No unnecessary cards or containers have been added.
- [ ] No unnecessary text has been added.
- [ ] No unnecessary buttons have been added.
- [ ] The layout works at different window sizes.
- [ ] The UI feels like ModIt.
- [ ] The interface is appropriate for the specific game.
- [ ] The UI remains consistent with the other game integrations.
- [ ] Existing functionality has not been sacrificed for cosmetic simplicity.

If the feature fails these standards, reconsider the design before declaring it complete.

## Final rule

ModIt must prioritize clarity, readability, usability, and consistency over displaying as much information as
possible.

Every game may have a different management environment.

Every game may have different workflows.

Every game may require different tools.

But all of them must follow the same shared design philosophy.

Do not allow ModIt to gradually become cluttered, inconsistent, overly technical, or difficult to use as features are
added.

These rules are the shared UI/UX standard for the project and must be followed by every contributor.

---

**Where the design system lives in code:** colors, spacing and type sizes are tokens in
`src/ModIt.UI/Themes/Tokens.axaml`. Shared styles (text classes, cards, chips, buttons, lists) are in
`src/ModIt.UI/Themes/Controls.axaml`, and icons are in `src/ModIt.UI/Themes/Icons.axaml`. Use these instead of one-off
colors or sizes. UI_ARCHITECTURE.md describes the pages.
