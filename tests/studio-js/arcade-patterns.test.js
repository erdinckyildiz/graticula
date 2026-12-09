// Studio's Arcade reads text by a pattern and writes names in the reader's language (D-479): Number(text, pattern),
// DateOnly(text, format), Time(text, format) and Text(date, format) with a locale. Expected values are the ones the
// function reference prints (developers.arcgis.com/arcade/function-reference/math_functions/#number,
// date_functions/#dateonly, date_functions/#time, text_functions/#text, read 2026-12-10); the Turkish names are Intl's,
// asserted against Intl rather than against a table written here.
// Run: node --test tests/studio-js
"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const A = require(path.join(__dirname, "..", "..", "src", "Graticula.Host", "wwwroot", "arcade.js"));

const run = (source, locale = "en-US") => A.evaluate(source, {}, { zone: "UTC", locale });
const text = (source, locale) => A.toText(run(source, locale));

function equal(source, expected, locale) {
  const found = run(source, locale);
  if (typeof expected === "number" && Number.isNaN(expected)) assert.ok(Number.isNaN(found), `${source} -> ${found}`);
  else assert.deepStrictEqual(found, expected, source);
}

test("Number reads a text by a pattern: every example of the reference", () => {
  equal("Number('1,365', ',###')", 1365);
  equal("Number('abc10def', 'abc##def')", 10);
  equal("Number('10.456','00.00##')", 10.456);
  equal("Number('10.4','00.00##')", NaN);
  equal("Number('12,12,456', ',##,###')", 1212456);
  equal("Number('-12,23,345', ',##,###;-,##,###')", -1223345);
  equal("Number('99.99%', '#.##%')", 0.9999);
});

test("Number's pattern: what is missing, what is literal, a minus and an empty pattern", () => {
  equal("Number('12', '000')", NaN); // fewer integer digits than the pattern's zeros
  equal("Number('abc10', 'abc##def')", NaN); // the literal suffix must be there
  equal("Number('-42', '#')", -42); // INFERRED: a single positive pattern reads a leading minus
  equal("Number('Basement 2', 'Floor #;Basement #')", -2);
  equal("Number('42', '')", 42); // an empty pattern is Number(value)
  equal("Number('', '#')", NaN);
});

test("Number reads ',' and '.' the same in every locale (INFERRED, ADR-313 §7 (o)): one record, one answer", () => {
  equal("Number('1,365.5', '#,###.#')", 1365.5, "tr-TR");
  equal("Number('1,365.5', '#,###.#')", 1365.5, "en-US");
  equal("Number('1.365,5', '#,###.#')", NaN, "tr-TR");
  // The decimal point is a point, not any character.
  equal("Number('10x456','00.00##')", NaN);
});

test("DateOnly reads a text by a format: the reference's example, and the tokens it lists", () => {
  assert.equal(text('DateOnly("10 Jan 2022","D MMM Y")'), "2022-01-10");
  assert.equal(text('DateOnly("2022-03-07","Y-MM-DD")'), "2022-03-07");
  assert.equal(text('DateOnly("Monday, March 7, 2022","dddd, MMMM D, Y")'), "2022-03-07");
  assert.equal(text('DateOnly("07/03/22","DD/MM/YY")'), "2022-03-07");
  assert.equal(text('DateOnly("1/2/70","D/M/YY")'), "1970-02-01"); // INFERRED: 69–99 are the 1900s
  assert.equal(text('DateOnly("2024 60","Y DDD")'), "2024-02-29"); // the ordinal day of a leap year
  assert.equal(run('DateOnly("31 Feb 2022","D MMM Y")'), null); // no such day
  assert.equal(run('DateOnly("10 Foo 2022","D MMM Y")'), null); // no such month
  assert.equal(run('DateOnly("10 Jan","D MMM")'), null); // no year
  assert.equal(text('DateOnly("2023-05-11T13:43:18.990+01:00", "")'), "2023-05-11"); // an empty format is ISO
});

test("DateOnly reads names in the execution locale and in English, without regard to case (INFERRED)", () => {
  const months = new Intl.DateTimeFormat("tr-TR", { month: "long", timeZone: "UTC" });
  const august = months.format(Date.UTC(2023, 7, 1));
  assert.equal(text(`DateOnly("15 ${august} 2024","D MMMM Y")`, "tr-TR"), "2024-08-15");
  assert.equal(text(`DateOnly("15 ${august.toLocaleUpperCase("tr-TR")} 2024","D MMMM Y")`, "tr-TR"), "2024-08-15");
  assert.equal(text('DateOnly("15 August 2024","D MMMM Y")', "tr-TR"), "2024-08-15");
  assert.equal(run(`DateOnly("15 ${august} 2024","D MMMM Y")`, "en-US"), null);
});

test("Time reads a text by a format: the reference's examples and the twelve-hour clock", () => {
  assert.equal(text('Time("12 05 04", "HH MM ss")'), "12:05:04"); // the page's MM reads minutes (INFERRED)
  assert.equal(text('Time("1:20 PM", "h:mm A")'), "13:20:00");
  assert.equal(text('Time("12:00 am", "hh:mm A")'), "00:00:00");
  assert.equal(text('Time("23:59:58.250", "HH:mm:ss.SSS")'), "23:59:58.250");
  assert.equal(run('Time("13:20 PM", "h:mm A")'), null);
  assert.equal(run('Time("24:00", "HH:mm")'), null);
  assert.equal(run('Time("noon", "HH:mm")'), null);
  assert.equal(text('Time("1:20 PM", "")'), "13:20:00"); // an empty format reads as one argument does
  // Numbers are still hours and minutes.
  assert.equal(text("Time(9, 30)"), "09:30:00");
});

test("Text writes day and month names in the execution locale, from Intl", () => {
  assert.equal(text("Text(Date(2016, 9, 25, 8, 43, 11), 'dddd, MMMM D, Y @ h:m:s')"),
    "Tuesday, October 25, 2016 @ 8:43:11");
  assert.equal(text("Text(Date(2023, 8, 14, 10, 4, 49), 'ddd, MMM D, Y h:mm:ss A')"), "Thu, Sep 14, 2023 10:04:49 AM");

  const tr = (options, ms) => new Intl.DateTimeFormat("tr-TR", { ...options, timeZone: "UTC" }).format(ms);
  const day = Date.UTC(2016, 9, 25);
  assert.equal(text("Text(Date(2016, 9, 25, 8, 43, 11), 'dddd, D MMMM Y')", "tr-TR"),
    `${tr({ weekday: "long" }, day)}, 25 ${tr({ month: "long" }, day)} 2016`);
  assert.equal(text("Text(DateOnly(2016, 9, 25), 'ddd D MMM')", "tr-TR"),
    `${tr({ weekday: "short" }, day)} 25 ${tr({ month: "short" }, day)}`);
  // Not English: the names Intl gives for Turkish are not the English ones.
  assert.notEqual(tr({ month: "long" }, day), "October");
  // A stays AM and PM in every locale (INFERRED).
  assert.equal(text("Text(Date(2016, 9, 25, 20, 0, 0), 'h A')", "tr-TR"), "8 PM");
  // Concatenate's pattern goes the same way.
  assert.equal(text("Concatenate([DateOnly(2016, 9, 25)], '', 'MMMM')", "tr-TR"), tr({ month: "long" }, day));
});

test("a locale Intl does not know falls back to English rather than failing", () => {
  assert.equal(text("Text(DateOnly(2016, 9, 25), 'MMMM')", "zz-NOT-A-LOCALE"), "October");
});

test("a text read and written in one locale comes back the same", () => {
  assert.equal(text("Text(DateOnly(Text(DateOnly(2024, 1, 29), 'D MMMM Y'), 'D MMMM Y'), 'D MMMM Y')", "tr-TR"),
    text("Text(DateOnly(2024, 1, 29), 'D MMMM Y')", "tr-TR"));
});
