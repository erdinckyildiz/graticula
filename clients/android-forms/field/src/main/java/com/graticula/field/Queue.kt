package com.graticula.field

import android.content.ContentValues
import android.content.Context
import android.database.Cursor
import android.database.sqlite.SQLiteDatabase
import android.database.sqlite.SQLiteOpenHelper

/** The queue in the app's private storage, written position by position, so an app that is ended loses none. */
class StoredQueue(context: Context) : SQLiteOpenHelper(context, "positions.db", null, 1), FixQueue {
    private val columns = arrayOf("at", "x", "y", "accuracy", "altitude", "speed", "heading", "battery")

    override fun onCreate(db: SQLiteDatabase) = db.execSQL(
        "create table fix (at integer primary key, x real not null, y real not null, accuracy real, altitude real, speed real, heading real, battery integer)"
    )

    override fun onUpgrade(db: SQLiteDatabase, from: Int, to: Int) = Unit

    override fun add(fix: Fix) {
        writableDatabase.insertWithOnConflict("fix", null, ContentValues().apply {
            put("at", fix.at); put("x", fix.x); put("y", fix.y); put("accuracy", fix.accuracy); put("altitude", fix.altitude)
            put("speed", fix.speed); put("heading", fix.heading); put("battery", fix.battery)
        }, SQLiteDatabase.CONFLICT_IGNORE)
    }

    override fun count(): Int = readableDatabase.rawQuery("select count(*) from fix", null).use { it.moveToFirst(); it.getInt(0) }

    override fun next(most: Int): List<Fix> = readableDatabase.query("fix", columns, null, null, null, null, "at", most.toString()).use { c ->
        buildList {
            while (c.moveToNext()) add(Fix(
                c.getLong(0), c.getDouble(1), c.getDouble(2), c.some(3) { c.getFloat(3) }, c.some(4) { c.getDouble(4) },
                c.some(5) { c.getFloat(5) }, c.some(6) { c.getFloat(6) }, c.some(7) { c.getInt(7) },
            ))
        }
    }

    private fun <T> Cursor.some(i: Int, read: () -> T): T? = if (isNull(i)) null else read()

    override fun sent(until: Long) { writableDatabase.delete("fix", "at <= ?", arrayOf(until.toString())) }

    override fun clear() { writableDatabase.delete("fix", null, null) }
}
