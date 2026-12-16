ID = 'ch19'
AR_NUM, EN_NUM, EN_NUM_TOC = 'الفصل التاسع عشر', 'CHAPTER NINETEEN', 'Chapter 19'
AR_TITLE, EN_TITLE = 'الحالة الثانية: الطبيب يراجع النتائج ويقرّر', 'Case two: the doctor reviews the results and decides'
AR_TOC, EN_TOC = 'الحالة الثانية: مراجعة النتائج', 'Case two: the results review'
AR_RUN, EN_RUN = 'الفصل التاسع عشر · مراجعة النتائج', 'Chapter 19 · The results review'
AR_PATH = 'الطريق: <b>التشخيص ← متابعة النتائج</b>؛ ثم <b>المرضى والاستقبال ← سجل المرضى</b>، فملف المريض، فتبويب <b>الزيارات</b>'
EN_PATH = 'The way: <b>Diagnostics › Result follow-up</b>; then <b>Patients &amp; front desk › Patient registry</b>, the patient file, and its <b>Visits</b> tab'
AR = '''
  <p class="open"><span class="w">اكتملت</span> نتائج الحالة الثانية: صورة الدم الكاملة والبروتين التفاعلي من المختبر، وأشعة الصدر المعتمدة. وكل نتيجة تبقى مع الطبيب الذي طلبها حتى يسجّل ما تمّ بشأنها، فلا تضيع نتيجة بين الأقسام. ويجدها الطبيب في شاشة <b>متابعة النتائج</b>، وفيها ثلاثة تبويبات: <b>نتائجي للمراجعة</b>، و<b>طلباتي بانتظار النتيجة</b>، و<b>المتأخرة لدى الجميع</b> لرئيس القسم.</p>
  <p>وفي كل صفّ: المريض، والنتيجة مع ما خرج منها عن الطبيعي، ودرجتها (طبيعية، أو غير طبيعية، أو حرجة)، والموعد الذي تجب المراجعة قبله: الحرجة خلال 24 ساعة، وغير الطبيعية خلال 72 ساعة، والطبيعية خلال 7 أيام. فإذا فات الموعد ظهرت علامة <b>متأخرة</b>. ونتائج هذه الحالة غير طبيعية كلها، وقد تأخرت مراجعة التحليلين عن موعدها، فظهرت عليهما العلامة.</p>
  <p>يضغط الطبيب <b>تمت المراجعة</b> في صفّ النتيجة، فيختار <b>ما الذي تم</b>: لا يلزم إجراء، أو أُبلغ المريض، أو عُدّل العلاج، أو حُجزت متابعة، أو طُلب إعادة الفحص. ويكتب ملاحظة، وهي مطلوبة ما لم يكن الإجراء «لا يلزم إجراء». ولا يُقبل «لا يلزم إجراء» لنتيجة حرجة. ثم يضغط <b>تسجيل المراجعة</b>، ويسأل النظام قبل الحفظ، فتخرج النتيجة من القائمة. وإذا كانت النتيجة لغيره، سلّمها بزر <b>تسليم</b> إلى طبيب آخر مع ذكر السبب.</p>
  <p>ثم يسجّل الطبيب قراره في الزيارة نفسها. والزيارة الموقّعة لا تُعدَّل، فيُضاف القرار إليها: من <b>سجل المرضى</b> يُفتح ملف المريض، ثم تبويب <b>الزيارات</b>، ثم الزيارة. وفي أسفلها بطاقة <b>الإضافات والتصحيحات</b>، وفيها زر <b>إضافة أو تصحيح</b>. يختار الطبيب النوع (إضافة أو تصحيح) والجزء المعني من السجل، ويكتب النص. ثم يضغط <b>توقيع وإضافة</b>، ويسأل النظام قبل الحفظ. وتبقى الإضافة تحت الزيارة باسم كاتبها ووقتها، ولا تُعدَّل ولا تُحذف.</p>
  <aside class="values"><h4>القيم المستعملة</h4><dl>
    <dt>صورة الدم</dt><dd>كريات الدم البيضاء 15.8 والعدلات 84% · عُدّل العلاج</dd>
    <dt>البروتين التفاعلي</dt><dd>96 ملغ/لتر · عُدّل العلاج</dd>
    <dt>أشعة الصدر</dt><dd>التهاب رئوي في الفص السفلي الأيمن · عُدّل العلاج</dd>
    <dt>الإضافة</dt><dd>الجزء: النتائج والقراءات · التشخيص: التهاب رئوي مكتسب من المجتمع، خفيف الشدة (<span class="ltr">CURB-65 = 0</span>) · القرار: مضاد حيوي فموي سبعة أيام في زيارة متابعة اليوم، مع خافض حرارة، ومراجعة بعد 48 ساعة</dd>
  </dl></aside>
  <figure><img src="img/49-case2-results-inbox.png" alt=""><figcaption><span class="fn">الشكل 48</span>متابعة النتائج بعد البحث برقم ملف المريض: نتائجه الثلاث للمراجعة، ودرجة كلٍّ منها، وموعد مراجعتها، وعلامة «متأخرة».</figcaption></figure>
  <figure><img src="img/50-case2-result-review.png" alt=""><figcaption><span class="fn">الشكل 49</span>مراجعة نتيجة صورة الدم: ما الذي تم، والملاحظة.</figcaption></figure>
  <figure><img src="img/51-case2-results-addendum.png" alt=""><figcaption><span class="fn">الشكل 50</span>الزيارة الموقّعة وتحتها إضافة الطبيب: النتائج، والتشخيص، والقرار، باسم الطبيب ووقت الإضافة. وفوقها بطاقة الوصفة فارغة، إذ لم يُوصف في الزيارة دواء.</figcaption></figure>
  <p class="note">يُظهر شريط رحلة المريض خطوة «مراجعة النتائج مع الطبيب» في اليومين التاليين لتوقيع الزيارة. وبعدهما تبقى النتائج في <b>متابعة النتائج</b> حتى تُراجَع.</p>
  <p>والزيارة الأولى موقّعة بلا وصفة، والصيدلية لا تصرف إلا من وصفة زيارة موقّعة. فيُستدعى المريض إلى زيارة متابعة يُوصف فيها المضاد الحيوي، وهي موضوع الفصل التالي.</p>
'''
EN = '''
  <p class="open"><span class="w">Case</span> two's results are all in: the complete blood count and the C-reactive protein from the laboratory, and the signed chest X-ray. Every result stays with the doctor who ordered it until that doctor records what was done about it, so no result is lost between departments. The doctor finds them on the <b>Result follow-up</b> screen. It has three tabs: <b>My results to review</b>, <b>My orders awaiting a result</b>, and, for the head of department, <b>Overdue — every owner</b>.</p>
  <p>Each row shows the patient, the result with what came out of range, its grade (normal, abnormal or critical), and the time by which it must be reviewed: a critical result within 24 hours, an abnormal one within 72 hours, a normal one within 7 days. Past that time the row is marked <b>Overdue</b>. All of this case's results are abnormal, and the review of the two tests is past its time, so they carry the mark.</p>
  <p>The doctor presses <b>Reviewed</b> on the result's row and chooses <b>What was done</b>: no action needed, patient informed, treatment changed, follow-up booked, or test repeated. A note is required unless the choice is “no action needed”, and “no action needed” is refused for a critical result. Then <b>Record the review</b>; the system asks before saving, and the result leaves the list. A result that belongs to someone else is passed on with <b>Hand over</b>, to another doctor, with the reason.</p>
  <p>The doctor then records the decision on the visit itself. A signed visit is never edited, so the decision is added to it: from the <b>Patient registry</b>, open the patient file, then the <b>Visits</b> tab, then the visit. At its foot, the <b>Addenda and corrections</b> card has the <b>Add an addendum or a correction</b> button. The doctor chooses the kind (addendum or correction) and the part of the record, and writes the text. Then <b>Sign and add</b>; the system asks before saving. The addendum stays under the visit with its author's name and time, and is never edited or deleted.</p>
  <aside class="values"><h4>The values used</h4><dl>
    <dt>Blood count</dt><dd>white cells 15.8, neutrophils 84% · treatment changed</dd>
    <dt>C-reactive protein</dt><dd>96 mg/L · treatment changed</dd>
    <dt>Chest X-ray</dt><dd>right lower lobe pneumonia · treatment changed</dd>
    <dt>The addendum</dt><dd>part: results and readings · diagnosis: community-acquired pneumonia, mild (CURB-65 = 0) · decision: an oral antibiotic for seven days at a follow-up visit today, with an antipyretic, and a review in 48 hours</dd>
  </dl></aside>
  <figure><img src="img/en/49-case2-results-inbox.png" alt=""><figcaption><span class="fn">Figure 48.</span>Result follow-up in English: the results waiting for the doctor, each with its grade, its review-by time and, past that time, the “Overdue” mark. (Case two's three results were reviewed from the Arabic screen, so they have already left this list.)</figcaption></figure>
  <figure><img src="img/en/50-case2-result-review.png" alt=""><figcaption><span class="fn">Figure 49.</span>The review window, opened on a waiting result: what was done, and the note. (Shown, then cancelled.)</figcaption></figure>
  <figure><img src="img/en/51-case2-results-addendum.png" alt=""><figcaption><span class="fn">Figure 50.</span>The signed visit with the doctor's addendum beneath it: the results, the diagnosis and the decision, under the doctor's name and time (the doctor wrote it in Arabic). Above it, the prescription card is empty: no medicine was prescribed at the visit.</figcaption></figure>
  <p class="note">The patient's journey bar shows the “results review with the doctor” step for two days after the visit is signed. After that, the results stay in <b>Result follow-up</b> until they are reviewed.</p>
  <p>The first visit was signed with no prescription, and the pharmacy dispenses only from a signed visit's prescription. So the patient is called back to a follow-up visit where the antibiotic is prescribed: the next chapter.</p>
'''
