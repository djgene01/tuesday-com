# Tuesday Academy

Open Academy in the desktop navigation or the mobile header. The welcome panel on Workspace offers the first lesson to existing and new users who have no learning history. Starting via that panel or dismissing it retires the prompt. The Academy link stays available.

Members and administrators get a nine-chapter HR for I.T walkthrough and six practical guides. Administrators get two additional guides on sharing and forecasting. Guests learn to use the partner space and review shared content. Viewers have a read-only board guide. The library filters by topic and searches titles and summaries. Each lesson has one knowledge check. Answering correctly records completion independently of how much video was watched.

## Practical series

![Tuesday Academy with three practical paths](assets/academy-paths.jpg)

| Path | Lessons | Access |
| --- | --- | --- |
| Customer journey | Your first enquiry · Build a campaign | Members and administrators |
| Connections | Run your AI team · Connect Google reporting | Administrators |
| Business operations | Read the results · Delegate the daily routine | Administrators |

Choose a path under the welcome video. Each lesson has eight chapters and a searchable English transcript. Try the steps with fictional data, confirm the exercise and answer the scenario question. Practice is self-reported. The quiz checks the answer without making changes to live accounts. After both lessons are complete, open the certificate from the path and select **Print or save PDF**. The date is the generation date. Certificates are personal and require continued access to the path.

## Media and progress

Keep the welcome media and all six practical MP4, JPG and VTT sets in src/Tuesday.Web/TrainingMedia together. The web project publishes them outside wwwroot and serves them to staff through authenticated range requests. The captions double as the search index. When replacing media, update the chapter times and duration in AcademyCatalog.cs and AcademyVideos.cs.

Progress is scoped by tenant, user and lesson ID. The server stores a resume position, completion flag and welcome dismissal. Playback checkpoints are sent periodically, on pause and on page exit. The original HR for I.T training example uses a fictional opportunity. The application links in each lesson open real work areas in another tab. Use a practice board for exercises.

For PostgreSQL, the AcademyProgress migration creates a separate table. Single-host SQLite adds the same table at startup without changing the core v1 version or existing rows. Previous releases can ignore this extension. No seed, reset or additional environment settings are needed.

## Academy coach

Members and administrators can ask about the current lesson if Hermes is connected. Under Experts, open Hermes agents & models and choose Academy coach to customise its model. Otherwise the managed gateway uses its default model. The request includes the question, lesson guidance and an empty stage list. No CRM or board records are fetched for the coach. The app does not store question history. Provider policies apply to submitted text. The gateway must have tools disabled. When offline, learners can still read the steps and take the quiz.

## Checks

Run dotnet test tests/Tuesday.Tests.Unit and dotnet test tests/Tuesday.Tests.Integration --filter "FullyQualifiedName~AcademyTests|FullyQualifiedName~Hermes". Verify the first-visit prompt, library, mobile layout, chapter seeking, captions, resume, quiz feedback, protected media and permissions for all four roles.
