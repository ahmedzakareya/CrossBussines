ID = 'ch31'
AR_NUM, EN_NUM, EN_NUM_TOC = 'الفصل الثلاثون', 'CHAPTER THIRTY', 'Chapter 30'
AR_TITLE, EN_TITLE = 'الحالة الثالثة: من سحب العينة إلى النتيجة المعتمدة', 'Case three: from the specimen to the verified result'
AR_TOC, EN_TOC = AR_TITLE, EN_TITLE
AR_RUN, EN_RUN = 'الفصل الثلاثون · المختبر', 'Chapter 30 · The laboratory'
AR_PATH = 'الطريق: <b>التشخيص ← المختبر</b>، ثم رقم الطلب في القائمة'
EN_PATH = 'The way: <b>Diagnostics › Laboratory</b>, then the order number in the list'
AR = '''
  <p class="open"><span class="w">يمر</span> كل تحليل بأربع خطوات: سحب العينة، واستلامها في المختبر، وإدخال النتيجة، واعتمادها. ولا يرى الطبيب النتيجة في ملف المريض إلا بعد الاعتماد. وفي هذا الفصل يمر التحليلان العاجلان اللذان طلبهما الطبيب في جولته، صورة الدم الكاملة LAB-000025 والبروتين سي التفاعلي LAB-000026، بالخطوات الأربع.</p>
  <h3>سحب العينة بمسح السوار والملصق</h3>
  <p>في صفحة الطلب يُضغط زر <b>سحب العينة</b>، فتُفتح نافذة فيها خانتان: <b>سوار المعصم</b> ويُمسح فيه رقم الملف المطبوع على سوار المريض، و<b>ملصق الأنبوب</b> ويُمسح فيه رقم الطلب المطبوع على ملصق الأنبوب. ثم يُضغط <b>تأكيد</b>. فإن لم يطابق السوار المريض أو لم يطابق الملصق الطلب رُفض السحب، وبذلك لا تُنسب عينة إلى غير صاحبها. وإن تعذّر المسح فزر <b>تعذّر المسح</b> يطلب كتابة السبب.</p>
  <p>فمُسح السوار MRN-100030 ثم ملصق الأنبوب LAB-000026، وسُحبت العينتان الساعة 03:30 بتوقيت الجناح.</p>
  <figure><img src="img/110-case3-lab-collect.png" alt=""><figcaption><span class="fn">الشكل 87</span>نافذة سحب العينة: سوار المريض وملصق الأنبوب يُمسحان قبل التأكيد.</figcaption></figure>
  <h3>الاستلام في المختبر وإدخال النتائج</h3>
  <p>عند وصول الأنبوب إلى المختبر يُضغط زر <b>استلام</b> ويؤكَّد. ولا تُفتح خانات النتائج قبل الاستلام. ثم تُكتب قيمة كل مؤشر، ويضع النظام بجانبها المعدل الطبيعي والوحدة، ويعلّم ما خرج عن المعدل بالحرف <b>H</b> (مرتفع) أو <b>L</b> (منخفض) بالأحمر. ويكتب أخصائي المختبر تعليقه، ثم يُضغط <b>حفظ</b>.</p>
  <p>فجاءت صورة الدم: كريات الدم البيضاء 15.8 (مرتفعة)، والعدلات 86% (مرتفعة)، وبقية المؤشرات في المعدل. وجاء البروتين سي التفاعلي 142 mg/L (مرتفع بوضوح). وكلاهما يوافق الإنتان الذي كتبه الطبيب في قائمة المشكلات.</p>
  <h3>الاعتماد</h3>
  <p>الاعتماد على مرحلتين: الفني يُدخل النتيجة، والأخصائي يعتمدها. ويُضغط زر <b>اعتماد النتيجة</b> فيسأل النظام: «تأكيد اعتماد النتائج؟ بعد الاعتماد تصل للطبيب وملف المريض ولا يمكن تعديلها». وبعد التأكيد تُقفل النتيجة ويظهر عليها وسم <b>معتمدة</b>.</p>
  <p class="note">لا يعتمد الشخص نتيجةً أدخلها هو، إلا من يملك صلاحية إدارة المستشفى. وقد أُدخلت النتائج هنا واعتُمدت من حساب واحد لأن له هذه الصلاحية في بيئة التجربة. أما في التشغيل فيعتمد النتيجةَ شخص غير الذي أدخلها.</p>
  <figure><img src="img/111-case3-lab-verified.png" alt=""><figcaption><span class="fn">الشكل 88</span>صورة الدم بعد الاعتماد: القيم المرتفعة بالأحمر وعليها H، وتعليق الأخصائي تحتها.</figcaption></figure>
  <h3>النتيجة في ملف المريض</h3>
  <p>وبعد الاعتماد تظهر النتائج في ملف المريض في تبويب <b>نتائج التحاليل</b>، ويظهر بجانب اسم التبويب عدد النتائج المعتمدة. ويُعرض كل تحليل بتاريخ اعتماده ومؤشراته وتعليق المختبر، والتحليل الذي فيه قيمة خارج المعدل تكون أيقونته حمراء. ومن هنا يقرأ الطبيب النتيجة في جولته التالية.</p>
  <figure><img src="img/112-case3-lab-file.png" alt=""><figcaption><span class="fn">الشكل 89</span>ملف المريض، تبويب نتائج التحاليل: التحليلان المعتمدان.</figcaption></figure>
  <aside class="values"><h4>القيم المستخدمة</h4><dl>
    <dt>المسح</dt><dd>السوار MRN-100030 · الملصق LAB-000025 وLAB-000026</dd>
    <dt>صورة الدم</dt><dd>WBC 15.8 H · RBC 4.60 · HGB 13.4 · HCT 40.1 · PLT 210 · NEUT 86 H</dd>
    <dt>البروتين سي</dt><dd>142 mg/L H (المعدل ≤ 5.0)</dd>
    <dt>الأوقات</dt><dd>السحب 03:30 · الاستلام 03:32 · الاعتماد 03:37</dd>
  </dl></aside>
'''
EN = '''
  <p class="open"><span class="w">Every</span> test goes through four steps: the specimen is collected, received in the lab, resulted and verified. The doctor sees the result in the patient file only once it is verified. This chapter takes the two urgent tests the doctor ordered on the round through all four steps: the complete blood count LAB-000025 and the C-reactive protein LAB-000026.</p>
  <h3>Collecting with the wristband and the tube label</h3>
  <p>On the order's page, the <b>Collect</b> button opens a window with two fields. In <b>Wristband</b>, the file number printed on the patient's wristband is scanned. In <b>Tube label</b>, the order number printed on the tube's label is scanned. Then <b>Confirm</b> is pressed. If the wristband is not this patient's, or the label is not this order's, the collection is refused, so a specimen cannot be put against the wrong person. If the scan cannot be made, the <b>The scan cannot be made</b> button asks for the reason in writing.</p>
  <p>The wristband MRN-100030 and the tube label LAB-000026 were scanned, and both specimens were collected at 03:30 ward time.</p>
  <figure><img src="img/en/110-case3-lab-collect.png" alt=""><figcaption><span class="fn">Figure 87.</span>The collection window, shown on another order before anything is scanned: the wristband and the tube label are scanned before confirming.</figcaption></figure>
  <h3>Receiving in the lab and entering the results</h3>
  <p>When the tube reaches the lab, <b>Receive</b> is pressed and confirmed. The result fields stay closed until the specimen is received. Each analyte's value is then typed. The system shows the normal range and the unit beside it, and marks a value outside the range in red with <b>H</b> (high) or <b>L</b> (low). The lab specialist writes a comment, and <b>Save</b> is pressed.</p>
  <p>The blood count came back with white cells at 15.8 (high) and neutrophils at 86% (high); the other analytes were in range. The C-reactive protein came back at 142 mg/L (clearly high). Both fit the sepsis the doctor wrote on the problem list.</p>
  <h3>Verifying</h3>
  <p>Verification has two steps: a technician enters the result and a specialist verifies it. <b>Verify result</b> asks: "Verify these results? Once verified they reach the doctor and the patient file and can no longer be changed." After confirming, the result is locked and marked <b>Verified</b>.</p>
  <p class="note">A person cannot verify a result they entered themselves unless they hold hospital management rights. Here one account entered and verified the results because it holds those rights in the test environment. In normal running, a different person verifies the result.</p>
  <figure><img src="img/en/111-case3-lab-verified.png" alt=""><figcaption><span class="fn">Figure 88.</span>The blood count after verification: high values in red with H, and the specialist's comment below.</figcaption></figure>
  <h3>The result in the patient file</h3>
  <p>Once verified, the results appear in the patient file on the <b>Lab results</b> tab, with the number of verified results beside the tab's name. Each test is shown with its verification time, its analytes and the lab's comment, and a test with a value out of range has a red icon. This is where the doctor reads the result on the next round.</p>
  <p>The lab's comments appear as the specialist wrote them, so here they stay in Arabic in the English screens.</p>
  <figure><img src="img/en/112-case3-lab-file.png" alt=""><figcaption><span class="fn">Figure 89.</span>The patient file, Lab results tab: the two verified tests.</figcaption></figure>
  <aside class="values"><h4>Values used</h4><dl>
    <dt>Scans</dt><dd>wristband MRN-100030 · labels LAB-000025 and LAB-000026</dd>
    <dt>Blood count</dt><dd>WBC 15.8 H · RBC 4.60 · HGB 13.4 · HCT 40.1 · PLT 210 · NEUT 86 H</dd>
    <dt>CRP</dt><dd>142 mg/L H (range ≤ 5.0)</dd>
    <dt>Times</dt><dd>collected 03:30 · received 03:32 · verified 03:37</dd>
  </dl></aside>
'''
