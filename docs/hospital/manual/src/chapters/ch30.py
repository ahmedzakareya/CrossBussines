ID = 'ch30'
AR_NUM, EN_NUM, EN_NUM_TOC = 'الفصل التاسع والعشرون', 'CHAPTER TWENTY-NINE', 'Chapter 29'
AR_TITLE, EN_TITLE = 'الحالة الثالثة: جولة الطبيب في الجناح', "Case three: the doctor's ward round"
AR_TOC, EN_TOC = AR_TITLE, EN_TITLE
AR_RUN, EN_RUN = 'الفصل التاسع والعشرون · جولة الطبيب', "Chapter 29 · The ward round"
AR_PATH = 'الطريق: <b>التنويم ← محطة التمريض</b>، ثم في صف المريض زر <b>إجراءات</b>'
EN_PATH = "The way: <b>Inpatient › Nursing station</b>, then the <b>Actions</b> button on the patient's row"
AR = '''
  <p class="open"><span class="w">في</span> جولة الطبيب على الجناح تُكتب مشكلات المريض، وتُوضع خطة الرعاية، ويُطلب ما يلزم من التحاليل. وهذا كله من صف المريض في محطة التمريض، من زر <b>إجراءات</b>.</p>
  <h3>قائمة المشكلات</h3>
  <p>من <b>إجراءات ← المشكلات وخطة الرعاية</b> تُفتح نافذة بتبويبين. وفي تبويب <b>قائمة المشكلات</b> يُبحث عن التشخيص برمزه أو اسمه في خانة <b>التشخيص (ICD-10)</b>، أو تُكتب المشكلة بالكلمات في <b>أو اكتب المشكلة</b>، ويُختار <b>النوع</b> (مزمنة أو حادة)، ثم تُضغط <b>إضافة إلى القائمة</b>. ويسأل النظام: «إضافة هذه المشكلة إلى قائمة المريض؟» قبل الحفظ.</p>
  <p>فكُتبت للمريض ثلاث مشكلات: داء السكري من النوع الثاني (E11.9) مزمنًا، وارتفاع ضغط الدم الأساسي (I10) مزمنًا، وكتب في ملاحظة كلٍّ منهما أن دواءه البيتي مُعلَّق أثناء الإنتان. والثالثة هي الإنتان نفسه، حادًّا، مع ملاحظة السيفترياكسون والمزارع. ولم نجد رمزًا للإنتان في قائمة التشخيصات المتاحة، فكُتب بالكلمات، وظهر في القائمة بلا رمز. والمشكلات الثلاث «نشطة»، وبجانب كل منها زر يُعلِّمها محلولة عند الشفاء.</p>
  <figure><img src="img/106-case3-problems.png" alt=""><figcaption><span class="fn">الشكل 83</span>قائمة المشكلات: مشكلتان مزمنتان برمزيهما، ومشكلة حادة مكتوبة بالكلمات.</figcaption></figure>
  <h3>خطة الرعاية</h3>
  <p>وفي تبويب <b>خطة الرعاية</b> يقترح النظام خطة من آخر التقييمات التمريضية. فلأن آخر تقييم Morse للمريض 45 (عالٍ) ظهر «مقترح: خطة الوقاية من السقوط» وبجانبه زر <b>كتابة الخطة</b>. وبضغطه امتلأ النموذج: <b>الاحتياج التمريضي</b> الوقاية من السقوط، و<b>الهدف</b> «عدم حدوث سقوط أثناء التنويم»، و<b>التدخلات</b> (السرير منخفض والفرامل مفعّلة، والجرس في متناول اليد، وجوارب مانعة للانزلاق، والمساعدة للحمام، وإعادة تقييم مورس يوميًّا)، و<b>المراجعة قبل</b> بعد يومين. ويمكن تعديل أي منها قبل الحفظ.</p>
  <p>وبعد <b>إضافة إلى الخطة</b> وتأكيد «إضافة هذا إلى خطة الرعاية؟» صارت الخطة في القائمة باسم كاتبها وتاريخها، ومعها زرا <b>تحقق الهدف</b> و<b>إيقاف</b>. ثم ظهر الاقتراح التالي: الوقاية من قرح الفراش من تقييم Braden (18، بسيط)، ولم نكتبه لأن الخطر بسيط.</p>
  <figure><img src="img/107-case3-careplan.png" alt=""><figcaption><span class="fn">الشكل 84</span>خطة الرعاية: خطة الوقاية من السقوط من الاقتراح، وفوقها الاقتراح التالي.</figcaption></figure>
  <p class="note">بعد الحفظ تبقى قيم الخطة في النموذج ولا يُفرَّغ، وقد سُجّل هذا لإصلاحه.</p>
  <h3>التحاليل والأشعة</h3>
  <p>ومن <b>إجراءات ← الفحوص والأشعة</b> تُفتح نافذة فيها التحاليل في عمود والأشعة في آخر، ويُعلَّم ما يُطلب ويُختار <b>روتيني</b> أو <b>عاجل</b> أو <b>فوري STAT</b> وتُكتب ملاحظة للمعمل. ولمتابعة الإنتان طُلب <b>صورة دم كاملة</b> و<b>بروتين سي التفاعلي</b> عاجلين. وبعد تأكيد «طلب 2 تحاليل وأشعة لـ…» ظهر الطلبان في «تحاليل وأشعة هذه الإقامة» برقمي LAB-000025 وLAB-000026 بحالة «مطلوب»، ودخلا قائمة عمل المعمل. ولم نجد تحليل اللاكتات في القائمة، فلم يُطلب.</p>
  <figure><img src="img/108-case3-tests.png" alt=""><figcaption><span class="fn">الشكل 85</span>طلب التحاليل من الجناح: صورة دم كاملة وبروتين سي التفاعلي، عاجلين.</figcaption></figure>
  <p>وكل تحليل يُطلب يُضاف بندًا في فاتورة الإقامة. فصارت في الفاتورة BILL-000100 أربعة بنود: الباراسيتامول 0.750، وصورة الدم 6.000، والبروتين سي 5.000 د.ك، والإقامة الجارية.</p>
  <figure><img src="img/109-case3-bill-four.png" alt=""><figcaption><span class="fn">الشكل 86</span>فاتورة الإقامة بعد الجولة: الدواء والتحليلان والإقامة الجارية.</figcaption></figure>
  <aside class="values"><h4>القيم المستخدمة</h4><dl>
    <dt>المشكلات</dt><dd>E11.9 مزمنة · I10 مزمنة · إنتان حادة (بلا رمز)</dd>
    <dt>خطة الرعاية</dt><dd>الوقاية من السقوط · Morse 45 · المراجعة 2026-12-20</dd>
    <dt>التحاليل</dt><dd>LAB-000025 صورة دم كاملة · LAB-000026 بروتين سي · عاجل</dd>
    <dt>بنود الفاتورة</dt><dd>LAB-CBC 6.000 · LAB-CRP 5.000 د.ك</dd>
  </dl></aside>
'''
EN = '''
  <p class="open"><span class="w">On</span> the doctor's round the patient's problems are written, a care plan is set and the tests needed are ordered. All of this is done from the patient's row on the nursing station, through the <b>Actions</b> button.</p>
  <h3>The problem list</h3>
  <p><b>Actions › Problems &amp; care plan</b> opens a window with two tabs. On the <b>Problem list</b> tab, the diagnosis is found by code or name in <b>Diagnosis (ICD-10)</b>, or the problem is written in words in <b>Or write the problem</b>. The <b>Kind</b> (chronic or acute) is chosen and <b>Add to the list</b> is pressed. The system asks "Add this problem to the patient's list?" before it saves.</p>
  <p>Three problems were written. Type 2 diabetes (E11.9) and essential hypertension (I10) were added as chronic, each with a note that the home medicine is held during the infection. The third is the sepsis itself, acute, with a note on the ceftriaxone and the cultures. The diagnosis list on offer has no code for sepsis, so it was written in words and shows on the list without a code. All three are "Active", and the button beside each marks it resolved once it is over.</p>
  <figure><img src="img/en/106-case3-problems.png" alt=""><figcaption><span class="fn">Figure 83.</span>The problem list: two chronic problems with their codes and one acute problem written in words.</figcaption></figure>
  <h3>The care plan</h3>
  <p>On the <b>Care plan</b> tab the system suggests plans from the latest nursing assessments. Because the patient's last Morse score is 45 (high), "Suggested: falls prevention plan" appears with a <b>Write the plan</b> button. Pressing it fills the form:</p>
  <ul>
    <li><b>Nursing need</b>: falls prevention.</li>
    <li><b>Goal</b>: "no fall during the stay".</li>
    <li><b>Interventions</b>: a low bed with the brakes on, the call bell within reach, non-slip socks, help to the bathroom and a daily Morse reassessment.</li>
    <li><b>Review by</b>: two days ahead.</li>
  </ul>
  <p>Any of these can be changed before saving.</p>
  <p>After <b>Add to the plan</b> and the confirmation "Add this to the care plan?", the plan was listed with its writer's name and date, and with the <b>Goal met</b> and <b>Stop</b> buttons. The next suggestion then appeared: pressure-ulcer prevention from the Braden score (18, low). It was not written, because the risk is low.</p>
  <figure><img src="img/en/107-case3-careplan.png" alt=""><figcaption><span class="fn">Figure 84.</span>The care plan: the falls prevention plan taken from the suggestion, with the next suggestion above it.</figcaption></figure>
  <p class="note">After saving, the plan's values stay in the form instead of clearing. This has been logged for a fix.</p>
  <h3>Tests and imaging</h3>
  <p><b>Actions › Tests &amp; imaging</b> opens a window with the lab tests in one column and imaging in the other. What is needed is ticked, <b>Routine</b>, <b>Urgent</b> or <b>STAT</b> is chosen, and a note can be written for the lab. To follow the sepsis, a <b>complete blood count</b> and a <b>C-reactive protein</b> were ordered as urgent. After the confirmation, both orders appeared under "This stay's tests and imaging" as LAB-000025 and LAB-000026, "Ordered", and went to the lab's worklist. Lactate is not on the list, so it was not ordered.</p>
  <figure><img src="img/en/108-case3-tests.png" alt=""><figcaption><span class="fn">Figure 85.</span>Ordering tests from the ward: a blood count and a C-reactive protein, both urgent.</figcaption></figure>
  <p>Each test ordered is added as a line on the stay bill. BILL-000100 now has four lines:</p>
  <ul>
    <li>the paracetamol, 0.750 KWD;</li>
    <li>the blood count, 6.000 KWD;</li>
    <li>the C-reactive protein, 5.000 KWD;</li>
    <li>the running accommodation.</li>
  </ul>
  <figure><img src="img/en/109-case3-bill-four.png" alt=""><figcaption><span class="fn">Figure 86.</span>The stay bill after the round: the medicine, the two tests and the running accommodation.</figcaption></figure>
  <aside class="values"><h4>Values used</h4><dl>
    <dt>Problems</dt><dd>E11.9 chronic · I10 chronic · sepsis acute (no code)</dd>
    <dt>Care plan</dt><dd>falls prevention · Morse 45 · review 2026-12-20</dd>
    <dt>Tests</dt><dd>LAB-000025 blood count · LAB-000026 CRP · urgent</dd>
    <dt>Bill lines</dt><dd>LAB-CBC 6.000 · LAB-CRP 5.000 KWD</dd>
  </dl></aside>
'''
