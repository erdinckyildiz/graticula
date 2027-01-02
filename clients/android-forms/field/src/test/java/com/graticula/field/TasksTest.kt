package com.graticula.field

import com.graticula.forms.FormState
import com.graticula.forms.Question
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.time.LocalDate

class TasksTest {
    private val say = Tasks.Say("Photo", "photo", "Comment", "Notes", "Where", "More", "Yes", "No")
    private val map = MapItem("m", "Valves", "ada", null, null)
    private fun work(at: String, more: String = "") = JSONObject("""{"item":"w","workflow":"Repairs","job":{"id":"j","number":7,"title":"Manhole","priority":"high","due":"2027-01-02","fields":{"depth":"2","note":"old"},
        "template":{"fields":[{"name":"depth","label":"Depth","type":"number"},{"name":"note","label":"Note","type":"long"},{"name":"ok","label":"Safe?","type":"yesno"}]},"location":{"type":"Point","coordinates":[27.0,38.5]},
        "files":[],"events":[{"kind":"comment","by":"bo","at":5,"text":"careful"}],"may":{"change":true},"at":[$at]$more}}""")
    private val step = """{"step":"a","name":"Look","kind":"manual","state":"active","since":100,"mine":true,"takes":false,"taken":null,"assign":{"to":"member"},"needs":["ok"],"needsFile":true}"""
    private val info = JSONObject("""{"objectIdField":"fid","hasAttachments":true,"capabilities":"Query,Update","fields":[{"name":"fid"},{"name":"esritask_status","domain":{"codedValues":[{"code":10,"name":"Unassigned"},{"code":11,"name":"Assigned"},{"code":12,"name":"In Progress"},{"code":13,"name":"Completed"}]}},
        {"name":"esritask_assignee"},{"name":"esritask_type","domain":{"codedValues":[{"code":0,"name":"Check"}]}},{"name":"esritask_description"},{"name":"esritask_notes"},{"name":"esritask_duedate"},{"name":"esritask_priority"}]}""")
    private val said = JSONObject("""{"layerId":"t","fieldSchema":{"assigneeField":{"name":"esritask_assignee"},"statusField":{"name":"esritask_status","codedValueDomain":{"keyMap":{"unassigned":"Unassigned","assigned":"Assigned","inProgress":"In Progress","completed":"Completed"}}},"taskTypeField":{"name":"esritask_type"}}}""")
    private val layer = Tasks.layer(map, said, JSONObject("""{"layerDefinition":{"definitionExpression":"area = 1"}}"""), "/rest/services/V/FeatureServer/0", info)!!
    private fun row(oid: Int, status: Int, who: String?) = Tasks.ofRow(layer, JSONObject("""{"attributes":{"fid":$oid,"esritask_status":$status,"esritask_assignee":${who?.let { "\"$it\"" }},"esritask_type":0,"esritask_description":"Open it","esritask_notes":"n","esritask_duedate":1798848000000,"esritask_priority":4},"geometry":{"x":27,"y":38}}"""), "ada")!!

    @Test fun onlyStepsThatWaitOnThePersonAreTasks() {
        val t = Tasks.ofJob(work(step + "," + step.replace("\"a\"", "\"b\"").replace("\"mine\":true", "\"mine\":false") + "," + step.replace("\"a\"", "\"c\"").replace("active", "failed")))
        assertEquals(listOf("job:j:a"), t.map { it.key }); assertEquals("Look", t[0].title); assertEquals("#7 Manhole", t[0].about); assertEquals(3, t[0].priority); assertEquals(27.0 to 38.5, t[0].place); assertTrue(t[0].mine)
        assertTrue(t[0].overdue(LocalDate.parse("2027-01-03"))); assertFalse(t[0].overdue(LocalDate.parse("2027-01-02")))
    }

    @Test fun aStepAsksForWhatItNeedsFirst() {
        val f = Tasks.form(Tasks.ofJob(work(step))[0], say)
        assertEquals(listOf("f_ok", "photo", "photos", "comment", "others"), f.root.body.map { it.name })
        assertEquals("yes", (f.root.body[0] as Question).required); assertEquals("yes", (f.root.body[1] as Question).required)
        val q = Tasks.form(Tasks.ofJob(work(step.replace("manual", "question").replace("\"needsFile\":true", "\"needsFile\":false,\"answers\":[\"Yes\",\"Part\"]")))[0], say)
        assertEquals("answer", q.root.body[0].name); assertEquals(listOf("Yes", "Part"), q.choices["answer"]!!.map { it.name })
    }

    @Test fun onlyWhatWasChangedIsSent() {
        val t = Tasks.ofJob(work(step.replace("\"needsFile\":true", "\"needsFile\":false")))[0]; val s = FormState(Tasks.form(t, say), "", "ada"); s.begin(Tasks.start(t), null)
        assertFalse(s.changed()); assertEquals(0, s.root.repeats["photos"]!!.size); assertEquals(1, s.problems().size)
        s.set(s.root, "f_ok", "yes"); s.set(s.root, "f_note", ""); s.set(s.root, "comment", " fine ")
        assertEquals(0, s.problems().size)
        val r = Tasks.finish(t, s.record().put("answers", s.save()), "ada").getJSONObject("task")
        assertEquals("yes", r.getJSONObject("fields").getString("ok")); assertTrue(r.getJSONObject("fields").isNull("note")); assertEquals(2, r.getJSONObject("fields").length()); assertEquals("fine", r.getString("comment")); assertFalse(r.has("answer"))
    }

    @Test fun aMapsTaskIsReadByItsLayersOwnCodes() {
        assertEquals("(area = 1) and (esritask_status <> 13 and (esritask_assignee = 'o''neil' or esritask_status = 10))", layer.query("o'neil"))
        val mine = row(1, 11, "ADA"); val free = row(2, 10, null)
        assertTrue(mine.mine); assertFalse(mine.begun); assertFalse(free.mine); assertEquals("Check", mine.title); assertEquals("Open it", mine.about); assertEquals(LocalDate.parse("2027-01-02"), mine.due)
        val up = { o: JSONObject -> o.getJSONArray("layers").getJSONObject(0).getJSONArray("updates").getJSONObject(0).getJSONObject("attributes") }
        assertEquals("ada", up(Tasks.change(free, "take", "ada")).getString("esritask_assignee")); assertEquals(11, up(Tasks.change(free, "take", "ada")).getInt("esritask_status"))
        assertFalse(up(Tasks.change(mine, "start", "ada")).has("esritask_assignee")); assertTrue(up(Tasks.change(mine, "release", "ada")).isNull("esritask_assignee"))
        val s = FormState(Tasks.form(mine, say), "", "ada"); s.begin(Tasks.start(mine), null); s.set(s.root, "notes", "done")
        val done = up(Tasks.finish(mine, s.record().put("answers", s.save()), "ada")); assertEquals(13, done.getInt("esritask_status")); assertEquals("done", done.getString("esritask_notes"))
    }

    @Test fun whatWaitsOnThePhoneIsAlreadyDoneThere() {
        val a = row(1, 11, "ada"); val b = row(2, 10, null); val c = row(3, 11, "ada")
        val finish = JSONObject().put("created", 2).put("task", JSONObject().put("key", a.key).put("act", "finish")); val take = JSONObject().put("created", 1).put("task", JSONObject().put("key", b.key).put("act", "take"))
        val refused = JSONObject().put("created", 1).put("message", "No.").put("task", JSONObject().put("key", c.key).put("act", "finish"))
        val now = Tasks.overlaid(listOf(a, b, c), listOf(finish, take, refused))
        assertEquals(listOf(b.key, c.key), now.map { it.key }); assertTrue(now[0].mine); assertEquals("No.", now[1].raw.getString("refused")); assertFalse(b.mine)
    }

    @Test fun lateComesFirstAndNearWhenAsked() {
        fun t(key: String, due: String?, priority: Int, x: Double) = Task(JSONObject().put("key", key).put("kind", "job").put("about", key).put("due", due).put("priority", priority).put("shape", JSONObject().put("x", x).put("y", 38.0)))
        val all = listOf(t("far", null, 4, 30.0), t("late", "2026-12-01", 1, 29.0), t("soon", "2027-02-01", 2, 27.0), t("later", "2027-03-01", 2, 28.0)); val day = LocalDate.parse("2027-01-02")
        assertEquals(listOf("late", "far", "soon", "later"), Tasks.sorted(all, day).map { it.key }); assertEquals(listOf("soon", "later", "late", "far"), Tasks.sorted(all, day, Tasks.Order.NEAR, 27.0 to 38.0).map { it.key })
        // What is due today comes before what weighs more.
        assertEquals(listOf("late", "today", "far"), Tasks.sorted(listOf(all[0], t("today", "2027-01-02", 1, 29.0), all[1]), day).map { it.key })
        assertEquals(1113.2, Tasks.metres(27.0 to 0.0, 27.01 to 0.0), 0.5)
    }

    @Test fun aNotificationFindsItsTask() {
        val all = Tasks.ofJob(work(step).put("item", "abc")) + row(5, 11, "ada")
        assertEquals("job:j:a", Tasks.linked("/studio/workflow.html?id=ABC#job=7", all).single().key); assertEquals(5L, Tasks.linked("/studio/item/x#task=0:5", all).single().raw.getLong("oid"))
        assertTrue(Tasks.linked("/studio/workflow.html?id=abc#job=8", all).isEmpty()); assertFalse(Tasks.concerns("/studio/stream.html?id=abc"))
    }

    @Test fun aStepFinishedBeforeItsAnswerWasLostIsNotSentAgain() {
        val j = JSONObject("""{"events":[{"kind":"finished","by":"Ada","step":"Look","at":120}]}""")
        assertTrue(Tasks.done(j, "Look", "ada", 100)); assertFalse(Tasks.done(j, "Look", "ada", 130)); assertFalse(Tasks.done(j, "Look", "bo", 100))
        assertEquals("0123456789abcdef0123456789abcdef", Tasks.mapOf("https://a/studio/map?webmap=0123456789abcdef0123456789abcdef")); assertNull(Tasks.mapOf("https://a/forms/1"))
        assertEquals(29.0 to 39.0, Tasks.middle(Tasks.esri(JSONObject("""{"type":"LineString","coordinates":[[28,38],[30,40]]}"""))!!)); assertEquals(0, JSONArray().length())
    }
}
