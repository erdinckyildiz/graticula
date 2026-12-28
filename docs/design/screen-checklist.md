# Screen checklist

> Derived 2026-12-13 from an outside design review ("Graticula Compact", produced with ChatGPT from our own screenshots and fixture, revision ab5bc5dc) and translated from its Turkish. ADR-350 §4 takes it as a review aid, not as decisions: each line is something a ux review checks a screen against, and a line that disagrees with an ADR loses to the ADR. One line is already rejected and is marked so below.

## Studio

### content — Content
*Pattern:* Catalog
- **The reader's question:** Which item do I need?
- **Shown first:** Search, item name, type and sharing status.
- **On request:** Scope, filters and the technical details of the selected item.
- **Main action:** Open the item.
- **Rules:**
  - On first open, search, the result list and the primary action are visible.
  - Filters open on request.
  - Item details and the Assistant do not take up space at the same time.
  - On a phone, the date is in the item details.

### content-mine — Content scopes (Mine and others)
*Pattern:* Catalog
- **The reader's question:** Which content scope am I searching in?
- **Shown first:** The active scope, the query and the results.
- **On request:** Other scopes and filters.
- **Main action:** Change the scope.
- **Rules:**
  - "Mine", "From my groups", "Organization", "Public", "Favorites" and the administrative view for an authorized user use the same table layout.
  - Show the selected scope and the active filters next to the result count.

### recycle — Recycle bin
*Pattern:* Catalog
- **The reader's question:** Which item can I bring back?
- **Shown first:** Item name, deletion date and restore.
- **On request:** Permanent deletion and the confirmation of the affected items.
- **Main action:** Restore.
- **Rules:**
  - Keep the deletion date and the restore action visible in the row.
  - Show permanent deletion above the bulk selection, with a separate confirmation.

### search — Search
*Pattern:* Catalog
- **The reader's question:** Which result holds the item I am looking for?
- **Shown first:** Query, scope and result list.
- **On request:** Sorting and type filters.
- **Main action:** Open the result.
- **Rules:**
  - Show the query and the search scope together above the results.
  - In the results, type, owner and source organization stay readable.

### new-item — New item
*Pattern:* Dialog
- **The reader's question:** What type of item will I create?
- **Shown first:** Item type and source selection.
- **On request:** The fields for the selected type, validation and preview.
- **Main action:** Next.
- **Rules:**
  - Go from the choice of item type into the workflow.
  - For files, registered data, defined layers, forms and the other real types, show the fields step by step.
  - In the last step, summarize the target name and the sharing.

### groups — Groups
*Pattern:* Catalog
- **The reader's question:** How do I find the group I need?
- **Shown first:** Group name, my current membership and the join policy.
- **On request:** Group filter and membership details.
- **Main action:** Open the group.
- **Rules:**
  - Keep the "All groups", "My groups" and "Can join" scopes on one line.
  - On phone and desktop, give the create-group button a clear name.

### group-detail — Group page
*Pattern:* Detail
- **The reader's question:** What can I do with this group?
- **Shown first:** Group name, my membership role and the related items.
- **On request:** Membership actions, invitations and group policies.
- **Main action:** Open the relevant tab.
- **Rules:**
  - The group name, the user's role and the join policy are in the header.
  - Content and members are on separate tabs and use the same list layout.
  - Group settings stay conditional on the role.

### account — Account menu
*Pattern:* Settings
- **The reader's question:** What do I want to do with my account?
- **Shown first:** Profile and sign-out. The active organization.
- **On request:** Language, appearance and security preferences; the number format is in the profile (ADR-351).
- **Main action:** Open the profile or a preference.
- **Rules:**
  - Keep the main navigation apart from the account preferences.
  - Profile, security, appearance and language are reached from the same account panel; the number format is one step
    on, in the profile, beside the language (ADR-351).
  - Sign-out stays visible.

### profile — Profile
*Pattern:* Detail
- **The reader's question:** Which account am I looking at?
- **Shown first:** Member name, organization and role.
- **On request:** Avatar editing, session security and personal access settings.
- **Main action:** Edit the profile.
- **Rules:**
  - Identity and membership details are at the top.
  - Photo editing, session security and personal access keys (if there are any) are in separate sections.

## Organization

### members — Members
*Pattern:* Catalog
- **The reader's question:** Which member's access am I managing?
- **Shown first:** Member name, role and last sign-in.
- **On request:** Group and membership filters, and the effect on ownership.
- **Main action:** Open the member.
- **Rules:**
  - Make the role and the last sign-in quick to read apart.
  - On a phone, label the role under the member.
  - The confirmation for removing or disabling a member states its effect.

### new-member — Add a member
*Pattern:* Dialog
- **The reader's question:** Which access will the new member start with?
- **Shown first:** Member identity, user type, role and sign-in method.
- **On request:** Custom role details and a preview of the effect on access.
- **Main action:** Add the member.
- **Rules:**
  - Membership type, organization role and first sign-in method are separate fields.
  - Before a change to role or user type is saved, show it with its results.

### general — Organization: General
*Pattern:* Settings
- **The reader's question:** How do the organization's name and description look?
- **Shown first:** Name, description, and a save action when they change.
- **On request:** Comment policy and sign-in addresses.
- **Main action:** Save the organization details.
- **Rules:**
  - Name and description are a short form.
  - Next to the comment policy control, show that it saves automatically.
  - Make the sign-in addresses easy to copy.

### organization-theme — Organization: Theme
*Pattern:* Settings
- **Rules:**
  - Choose a preset or set the header and button colours.
  - Preview the changes, then save them.
  - The optional logo sits under its own control.

### org-map — Organization: Map
*Pattern:* Settings
- **The reader's question:** Which basemap will new maps open with?
- **Shown first:** Gallery group and default basemap. Show the active basemap only when it differs from the selection.
- **On request:** Supported item types, Web Mercator, sharing permission and the basemap setting in System.
- **Main action:** Save the map settings.
- **Rules:**
  - Default map, basemap and initial extent can be scanned under separate headings.
  - Do not let the preview overflow the settings form.

### geocoding — Organization: Geocoding
*Pattern:* Settings
- **The reader's question:** Which locator does address search use first?
- **Shown first:** The active locator order and status.
- **On request:** Service endpoint, source comparison and the effect on sharing.
- **Main action:** Save the order.
- **Rules:**
  - Show the locator order in a compact numbered list.
  - The order can also be changed with the keyboard.
  - Clearly tell the organization's locator apart from an external provider.

### org-ai — Organization: AI assistants
*Pattern:* Settings
- **The reader's question:** Which Assistant is active, and which permissions are open to external clients?
- **Shown first:** The active places of use, a summary of external client permissions, and a link to the related setting.
- **On request:** Connection and model assignments, budget, and call and token details.
- **Main action:** Open the related section.
- **Rules:**
  - Connections, model assignments, budget, usage and external clients are listed at the top of the page.
  - Show the read, edit and manage permissions with their effective scope.
  - State the save behaviour next to the control.

### roles — Roles
*Pattern:* Catalog
- **The reader's question:** What does this role let a member do?
- **Shown first:** Role name, type and the important privileges.
- **On request:** The detailed privilege matrix and the affected members.
- **Main action:** Review the role.
- **Rules:**
  - The role list and the privilege matrix are in separate panes.
  - Show the privilege categories under expandable groups.
  - Label default roles and custom roles.

### security — Organization: Security
*Pattern:* Settings
- **The reader's question:** Which methods can members sign in with?
- **Shown first:** The active methods, the two-step verification policy, and status.
- **On request:** Identity providers, app registrations and key generation.
- **Main action:** Open the related setting.
- **Rules:**
  - Present sign-in, two-step verification, identity providers, apps and access rules as sections with headings.
  - A revealed one-time key appears only in its own secure dialog.

### collaborations — Collaborations
*Pattern:* Catalog
- **The reader's question:** Which organizations is a collaboration active with, and is what they share up to date?
- **Shown first:** Organization name, direction and status.
- **On request:** Invitation options, scope, and the consequences of ending a collaboration.
- **Main action:** Open the collaboration.
- **Rules:**
  - Show the organization and the direction of the collaboration in the row.
  - Between two servers (ADR-372): a workspace says its group, its access and its last success, and a failed synchronization says why.
  - In the create-invitation, accept and end dialogs, state the target organization and the effect on content.

### webhooks — Webhooks
*Pattern:* Catalog
- **The reader's question:** Which events go to which address?
- **Shown first:** Webhook name, status and the result of the last delivery.
- **On request:** Event list, retries and secret key actions.
- **Main action:** Open the webhook details.
- **Rules:**
  - Event scope, enabled state and last delivery status are in the same list.
  - Keep the edit and test actions separate, and do not show the secret key again.

## Item pages

### item-overview — Item: Overview
*Pattern:* Detail
- **The reader's question:** Am I looking at the right item?
- **Shown first:** Name, type, sharing and open in map.
- **On request:** Service URL, EPSG, metadata and comments.
- **Main action:** Open in map.
- **Rules:**
  - Title, type, sharing and the open-in-map action are together.
  - The service URL, EPSG and layer count are in the summary.
  - Description, metadata and comments are below.

### item-data — Item: Data
*Pattern:* Catalog
- **The reader's question:** Which record or field of which layer am I looking at?
- **Shown first:** Layer selection and the attribute table.
- **On request:** Field definitions, domains, history and editing details.
- **Main action:** Choose a layer or a view.
- **Rules:**
  - The attribute table fills the content area.
  - The layer selection and the view switcher stay fixed.
  - Align the field type, domain, null and editable columns.
  - Before a restore from history, the difference between versions is readable.

### item-visualization — Item: Visualization
*Pattern:* Map
- **The reader's question:** How will the layer's look on the map change?
- **Shown first:** Map preview and the selected layer.
- **On request:** Style, labels, pop-ups and other drawing settings.
- **Main action:** Open the related tool.
- **Rules:**
  - The map preview is in the centre.
  - The layer, style, label and pop-up controls open according to context.
  - The change status, which is always visible, and the save action are on the same bar.

### item-settings — Item: Settings
*Pattern:* Settings
- **The reader's question:** What do I want to change in how this item behaves?
- **Shown first:** The active settings section and the unsaved-changes status.
- **On request:** Options that depend on type or role, such as tile cache, maintenance and ownership.
- **Main action:** Save the related setting.
- **Rules:**
  - General, feature layer, tile cache, data maintenance and ownership settings appear according to the item's permissions and type.
  - For sharing, go back to the common sharing dialog.
  - Deletion is in a separate section.

### imagery-item — Imagery item
*Pattern:* Editor
- **The reader's question:** How is the imagery drawn now?
- **Shown first:** The preview and the active display rule.
- **On request:** Image catalog, classes and raster functions.
- **Main action:** Preview or edit.
- **Rules:**
  - Keep the image processing and colour class settings side by side with the map.
  - Show mosaic images in a dense table with date and class columns.

### documents — Other item types (documents, locators and similar)
*Pattern:* Detail
- **The reader's question:** Where do I open this item, and who can see it?
- **Shown first:** Item name, type, sharing, and the main action for the type.
- **On request:** Linked data, publishing status and type-specific settings.
- **Main action:** Open the item.
- **Rules:**
  - Every type uses the same identity and sharing section.
  - The single main open or edit action for the type stands out.
  - For a locator, show the difference in source sharing next to the action.

### toolbox — Toolbox
*Pattern:* Detail
- **The reader's question:** Which tool will I run?
- **Shown first:** Tool name and its required inputs.
- **On request:** Optional parameters, run status and output details.
- **Main action:** Run the tool.
- **Rules:**
  - Separate the tool, parameter and output lists in one column.
  - Run status and errors are kept apart from parameter input.

## Server

### services — Services
*Pattern:* Catalog
- **The reader's question:** Which service is running, and which one needs action?
- **Shown first:** Service name, type and live status.
- **On request:** Folders, filters, service details and action confirmation.
- **Main action:** Open the service.
- **Rules:**
  - Align the folder tree with the table.
  - Keep name, service type, running status and row actions on the same line.
  - For start and stop, show the action to take and the current status in different places.

### service-detail — Service page
*Pattern:* Detail
- **The reader's question:** Is this service running, and which operations does it offer?
- **Shown first:** Service name, live status and the selected section.
- **On request:** Client endpoints, parameters, layer details and the operations log.
- **Main action:** Open the related section.
- **Rules:**
  - The service name, running status and actions stay in the header.
  - The four sections use the same inner navigation.
  - The Limits form shows units and current values.
  - Layer status is written apart from service status.

### service-parameters — Service: Parameters
*Pattern:* Settings
- **The reader's question:** Which service limit am I setting, and to what?
- **Shown first:** Limit name, current value and unit.
- **On request:** Default value, scope and an explanatory technical note.
- **Main action:** Save the parameters.
- **Rules:**
  - Show the time, request and size limits aligned with their units.
  - Next to each field, show whether the value is the default or specific to this service.

### service-layers — Service: Layers
*Pattern:* Catalog
- **The reader's question:** Which service layer has the problem?
- **Shown first:** Layer name, ID and status.
- **On request:** Endpoint, drawing details and diagnostic actions.
- **Main action:** Inspect the layer.
- **Rules:**
  - Layer ID, status, the endpoint in use and diagnostic actions are in one table.
  - Use a label that tells the layer's running status apart from the service status.

### publish — Publish
*Pattern:* Editor
- **The reader's question:** Which data will I publish, and under which name?
- **Shown first:** The current step and the source selection.
- **On request:** Layer tree, the selected layer's settings and pre-publish validation.
- **Main action:** Go to the next step.
- **Rules:**
  - On desktop, source selection, the publishing tree and the selected layer's settings are three panes.
  - On a phone, open them in the order source → structure → review.
  - Link each validation error to its row.

### sources — Data sources
*Pattern:* Catalog
- **The reader's question:** Which source is connected, and what does it feed?
- **Shown first:** Source name, type, connection status and usage.
- **On request:** Connection fields, file path and the services that use the source.
- **Main action:** Open the source.
- **Rules:**
  - Connection status, source type and the services that use it are in the list.
  - Test connection and save are clear, separate actions.
  - Local and remote path fields stay left-to-right.

### server-logs — Server logs
*Pattern:* Log
- **The reader's question:** Which service has the problem, and when did it start?
- **Shown first:** Time, level, source and a short message.
- **On request:** Time and level filters, the long message and technical details.
- **Main action:** Open the event.
- **Rules:**
  - Time, level, source and message are in the same table.
  - Filters are next to the table.
  - A long message opens from the row into a details pane.

### rest — REST services directory
*Pattern:* Catalog
- **The reader's question:** What is the technical address of the service I am looking for?
- **Shown first:** Folder, service name, type and link.
- **On request:** Parameters, raw JSON and endpoint details.
- **Main action:** Open the service link.
- **Rules:**
  - The technical directory stays shallow.
  - Folder, service type, link and JSON view are always in the same order.
  - Long endpoints are shown left-to-right and can be copied.

## System

### status — System status
*Pattern:* Detail
- **The reader's question:** Which part of the system needs attention?
- **Shown first:** Health verdict, last check and exceptions.
- **On request:** Metrics of healthy components, data store and route details.
- **Main action:** Open the component with the problem.
- **Rules:**
  - Show the health verdict and the last check first.
  - Present process, data store and route metrics mostly as a table or a key–value list.
  - Give a direct link to the route with the problem.

### organizations — Organizations
*Pattern:* Catalog
- **The reader's question:** Which organization's status am I managing?
- **Shown first:** Name, status and sign-in address.
- **On request:** Administrator assignment, and the effects of suspension and removal.
- **Main action:** Open the organization.
- **Rules:**
  - Align name, access address, status and administrator.
  - For suspend and remove, show the affected organization in the confirmation title.

### utilities — Utility services
*Pattern:* Catalog
- **The reader's question:** Which utility service is active?
- **Shown first:** Service name, type and status.
- **On request:** Endpoint, system permission and service details.
- **Main action:** Open the service.
- **Rules:**
  - The utility service list shows status, type and endpoint.
  - The header states whether the service is owned by the system or by an organization.

### machines — Machines
*Pattern:* Catalog
- **The reader's question:** Which machine needs action?
- **Shown first:** Machine name, role, status and last seen time.
- **On request:** Connection details and the effect of removal.
- **Main action:** Review the machine.
- **Rules:**
  - Machine, role, health and last seen time are on one line.
  - The confirmation names the machine to be removed.

### database — Database
*Pattern:* Detail
- **The reader's question:** Which database is primary, and is replication healthy?
- **Shown first:** Primary and standby roles, health and last check.
- **On request:** Replication details and the confirmation of a role change.
- **Main action:** Open the details.
- **Rules:**
  - Show the primary and standby status side by side, with clear labels.
  - If no standby is configured, show a short explanation.
  - Keep the role change and check actions separate.

### system-general — System: General
*Pattern:* Settings
- **The reader's question:** Which system setting am I changing?
- **Shown first:** The active settings section and the change status.
- **On request:** Advanced settings, and which organizations this setting affects.
- **Main action:** Save the section.
- **Rules:**
  - Divide the general settings by purpose.
  - Show save and pending changes at section level.
  - Use the same layout as the organization settings.

### backups — Backups
*Pattern:* Catalog
- **The reader's question:** Which backup can be restored?
- **Shown first:** Backup time and result.
- **On request:** Size, schedule, verification and the effect on the system.
- **Main action:** Review the backup.
- **Rules:**
  - Show the backup time, result and size in the row.
  - The schedule is a separate section.
  - The restore confirmation clearly states the backup ID and the effect on the system.

### process-logs — Process logs
*Pattern:* Log
- **The reader's question:** Which event happened on which machine?
- **Shown first:** Event time, level, machine and a short message.
- **On request:** Filters, context and message details.
- **Main action:** Open the event.
- **Rules:**
  - Use the same scanning layout as the Server logs.
  - The source field shows the machine or process ID.
  - The timestamp and the machine name stay on narrow screens too.

## Map, scene and apps

### map — Map Viewer
*Pattern:* Map
- **The reader's question:** What am I seeing on the map, and which tool am I using?
- **Shown first:** Map, title and save status.
- **On request:** Layers, the active tool, the Assistant, scale and other controls.
- **Main action:** Open a tool.
- **Rules:**
  - On first open, the map and the basic navigation are visible.
  - When Layers or the Assistant opens, the other panel closes. **Rejected (ADR-350 §4):** ArcGIS Map Viewer keeps the left contents panel and the right panel open together, ADR-259 chose that layout, and the review's own prototype draws both open.
  - On a phone, panels open from the bottom.
  - The unsaved-changes status is shown once.

### map-tools — Map Viewer tools
*Pattern:* Map
- **The reader's question:** Which layer will this tool affect?
- **Shown first:** Layer name and the basic setting of the selected tool.
- **On request:** Advanced options, warnings and the detailed result table.
- **Main action:** Preview the operation.
- **Rules:**
  - Styles, Filter, Pop-ups, Forms, Labels, measurement, analysis, search, basemap, bookmarks and print use a common panel skeleton.
  - The panel header shows the layer the tool applies to.
  - The table has an adjustable height.

### scene — Scene Viewer
*Pattern:* Map
- **The reader's question:** Which scene and which layer am I looking at?
- **Shown first:** 3D canvas, scene name and save status.
- **On request:** Layers, basemap, and details of content that failed to load.
- **Main action:** Open the layers.
- **Rules:**
  - The 3D canvas is in the centre.
  - The layer and basemap panels use the same alignment as Map Viewer.
  - When a 3D layer fails to load, name it in the panel.

### service-view — Service viewer
*Pattern:* Map
- **The reader's question:** What does this service show on the map?
- **Shown first:** Map, service name and the visible legend.
- **On request:** Service surface, source and detailed links.
- **Main action:** Inspect the layer.
- **Rules:**
  - Service type and data source are in the top bar.
  - The small control group does not cover the map area.
  - The description and the data extent stay reachable.

### sdk-map — SDK compatibility preview
*Pattern:* Map
- **The reader's question:** Which service surface does this preview use?
- **Shown first:** Map and service identity.
- **On request:** Loading details and compatibility information.
- **Main action:** Open the layers.
- **Rules:**
  - State which service surface the compatibility preview uses.
  - The interface shell uses the common colours and sizes.
  - If the map fails to load, show an error that names the service.

### stream — Stream layer view
*Pattern:* Map
- **The reader's question:** Is the stream connected, and when did the last event arrive?
- **Shown first:** Map, connection status and the last event.
- **On request:** Event list, event details and the reason for a connection error.
- **Main action:** Open the event.
- **Rules:**
  - Connection status and the time of the last event are at the top.
  - Keep the map apart from the event stream. On mobile, events are in a panel that opens.

### form-designer — Form designer
*Pattern:* Editor
- **The reader's question:** How does the selected question look in the form?
- **Shown first:** The active question and the form preview.
- **On request:** Question tree, field properties, report and inbox settings.
- **Main action:** Edit the question.
- **Rules:**
  - The question tree, the form preview and the selected question's settings are in three panes.
  - On a phone, use a view switcher.
  - Publishing, sharing, report and inbox settings stay under separate headings.

### form-fill — Form filling
*Pattern:* Settings
- **The reader's question:** Which question should I answer now?
- **Shown first:** The current question or section, progress and submit status.
- **On request:** Offline drafts, resubmission and detailed validation.
- **Main action:** Continue.
- **Rules:**
  - A single-column form.
  - Progress and connection status are in the header; submit or save draft is at the bottom.
  - A required-field error appears next to its question.

### dashboard — Dashboard
*Pattern:* Map
- **The reader's question:** Which information affects my decision?
- **Shown first:** Key metrics, the map and the active filter.
- **On request:** Element description, data source and a detailed table.
- **Main action:** Apply a filter.
- **Rules:**
  - Indicator metrics carry real data.
  - The control strip does not overlap the indicator content.
  - On a phone, the elements are in one column, in order of meaning.

### dashboard-editor — Dashboard editor
*Pattern:* Editor
- **The reader's question:** How does a change to the selected element look on the dashboard?
- **Shown first:** Canvas, selected element and save status.
- **On request:** Element list, data binding and visual settings.
- **Main action:** Edit the element.
- **Rules:**
  - The element tree, the live canvas and the selected element's data and format settings are side by side.
  - On a phone, one selected pane is shown.

## Assistant

### studio-assistant — Assistant in Studio
*Pattern:* Assistant
- **The reader's question:** Which content will the Assistant run this request on?
- **Shown first:** Content context, conversation and send.
- **On request:** Examples, adding data and a preview of changes.
- **Main action:** Send the request.
- **Rules:**
  - The Assistant opens on request and takes the place of the open item details.
  - One starter example is visible.
  - Other examples and technical details open on request.

### map-assistant — Assistant in Map Viewer
*Pattern:* Assistant
- **The reader's question:** Which map and which geometry is the Assistant working on?
- **Shown first:** Map context, conversation and send.
- **On request:** Examples, data attachment, marking and a preview of the proposed changes.
- **Main action:** Send the request.
- **Rules:**
  - On desktop, the right panel sits behind a thin divider.
  - On a phone, the panel withdraws while the user marks a point or shape, and an action bar stays.
  - The action preview names the affected layer.

### inline-assistant — Inline assistant on a field
*Pattern:* Dialog
- **The reader's question:** How will the suggestion change the current field?
- **Shown first:** The current field and the suggested value.
- **On request:** Generation details and error context.
- **Main action:** Apply the suggestion.
- **Rules:**
  - The helper opens next to the related input.
  - Preview the suggestion together with the field's current content.
  - Apply and cancel are clear actions, and an error does not erase the current content.

### server-assistant — Assistant in Server
*Pattern:* Assistant
- **The reader's question:** Which service or organization will the Assistant work on?
- **Shown first:** Service context, conversation and send.
- **On request:** The target of the operation, its preview and its possible effect on the service status.
- **Main action:** Send the request.
- **Rules:**
  - The panel opens together with the service list.
  - The context header states the organization scope.
  - For service actions, the target name and the current status are visible before confirmation.

### system-assistant — Assistant in System
*Pattern:* Assistant
- **The reader's question:** Which system object will the Assistant work on?
- **Shown first:** System scope, conversation and send.
- **On request:** Machine, service or backup details, and change confirmation.
- **Main action:** Send the request.
- **Rules:**
  - Show the system scope in the header.
  - Keep organization data and system operations apart.
  - In the action preview, the machine, service or backup reference is readable.

## Sign-in and states

### signin — Sign-in
*Pattern:* Settings
- **The reader's question:** How do I sign in to this organization?
- **Shown first:** Organization name, the active sign-in method and the required field.
- **On request:** Other methods, second factor and recovery.
- **Main action:** Sign in.
- **Rules:**
  - The organization name, the selected sign-in method and a single action to continue are visible.
  - Account, redirect and verification errors are next to the related field.
  - Long SSO button names wrap.

### states — Loading, empty, error and permission states
*Pattern:* State
- **The reader's question:** What is happening now, and what can I do?
- **Shown first:** The current state, the affected item, and the single recovery action if there is one.
- **On request:** Diagnostic details, only when they are needed.
- **Main action:** Retry or go back.
- **Rules:**
  - Loading keeps the current layout.
  - Empty, no results for the filter, and data error each get their own message.
  - When an action is not permitted, the reason is explained.
  - Unsaved changes stay visible.

## Dialogs

These rules apply to every dialog. The review lists 41 dialogs, but they repeat the same few rules.

1. **Dialogs that collect input** (new organization, new group, start or accept a collaboration, and most others): put identity and scope above the fields. Show validation next to the affected field. Keep Save and Cancel in a consistent footer.
2. **Confirmation dialogs** (remove, end, suspend and similar): show the affected object and the consequence before confirmation. Keep Cancel beside the action. Give the final feedback without removing the current context.
3. **Dialogs that show a one-time value** (a generated key or password): show the generated value only in this state. Put Copy beside the value. Explain which action closes the one-time view.
4. **Dialogs opened over a page keep that page's context.** The review gives two cases: the domain editor keeps the domain type and values visible while the Fields page stays underneath, and returns focus to the selected domain; the locator sharing dialog shows the locator, the source layer and the wider sharing scope together, and Cancel keeps the previous sharing selection.
