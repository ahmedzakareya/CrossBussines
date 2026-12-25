ID = 'labdevices'
AR_NUM, EN_NUM, EN_NUM_TOC = 'الفصل الخامس والثلاثون', 'CHAPTER THIRTY-FIVE', 'Chapter 35'
AR_TITLE, EN_TITLE = 'محللات المختبر وأجهزة نقطة الرعاية: النتائج تصل وحدها', 'Laboratory analysers and point-of-care devices: results arrive by themselves'
AR_TOC, EN_TOC = AR_TITLE, EN_TITLE
AR_RUN, EN_RUN = 'الفصل الخامس والثلاثون · محللات المختبر', 'Chapter 35 · Laboratory analysers'
AR_PATH = 'الطريق: <b>التشخيص ← واجهات الأجهزة</b> للربط، ثم <b>التشخيص ← المختبر</b> للنتائج'
EN_PATH = 'The way: <b>Diagnostics › Machine interfaces</b> for the link, then <b>Diagnostics › Laboratory</b> for the results'
AR = '''
  <p class="open"><span class="w">كثير</span> من محللات المختبر لا يتكلم HL7، بل يتكلم ASTM، وهي لغة المحللات منذ عقود. وأجهزة نقطة الرعاية التي تُستعمل بجانب السرير، كأجهزة قياس السكر وغازات الدم والتخثر، تتكلم POCT1-A. وفي هذا الفصل يُربط النوعان بالنظام: تصل النتائج وحدها إلى طلب المختبر الصحيح، ثم تأخذ مسار المختبر نفسه حتى الاعتماد.</p>
  <h3>كيف يتصل الجهاز</h3>
  <p>كل جهاز يُضاف له في <b>التشخيص ← واجهات الأجهزة</b> واجهة من نوع <b>نتائج المختبر</b> ومفتاحها، ويُظهر المفتاح مرة واحدة عند إنشائه. ثم يفتح مسؤول الخادم للواجهة منفذًا يحدد لغته: HL7، أو ASTM، أو POCT1A. ويتصل الجهاز بذلك المنفذ، ويعمل بصلاحيات الشخص الذي تعمل الواجهة باسمه. وشرح الطرق كلها في بطاقة <b>كيف يتصل الجهاز</b> أعلى الصفحة.</p>
  <figure><img src="img/149-devices-guide.png" alt=""><figcaption><span class="fn">الشكل 126</span>بطاقة «كيف يتصل الجهاز»: السطور الأخيرة لمحللات ASTM وأجهزة POCT1-A وموجات المراقبة.</figcaption></figure>
  <h3>محلل يتكلم ASTM</h3>
  <p>يبدأ الأمر في المختبر كما في <span class="xref" data-ref="ch31">الفصل الثلاثين</span>: يُطلب التحليل، ثم تُسحب العينة ويُستلم في المختبر. وعندما ينتهي المحلل يرسل نتائجه ومعها رقم الطلب، فيجد النظام الطلب برقمه، ويُدخل كل نتيجة في سطر المؤشر الذي يقرؤه، ثم يجيب المحلل بأنه استلم. وتبقى النتيجة «بانتظار الاعتماد» حتى يعتمدها أخصائي المختبر، كأي نتيجة أُدخلت باليد.</p>
  <p>وقبل ربط جهاز حقيقي تُجرَّب رسالته من زر <b>اختبار رسالة</b> في صف الواجهة: تُلصق الرسالة ويُضغط <b>اقرأ الرسالة</b>، فيظهر كل سطر من الجهاز وما يقرؤه النظام منه، والطلب الذي ستُسجَّل عليه. ولا يُحفظ شيء في هذه التجربة.</p>
  <figure><img src="img/150-astm-test-message.png" alt=""><figcaption><span class="fn">الشكل 127</span>اختبار رسالة ASTM: ستة أسطر مقروءة، والرسالة تذكر LAB-000034.</figcaption></figure>
  <p>وفي التجربة الحية أرسل محاكي المحلل على المنفذ نتائج صورة الدم الكاملة للطلب LAB-000034، فقُبلت كل أجزاء الرسالة، وظهرت النتائج الست في الطلب بانتظار الاعتماد، وفي سجل العينة «أُدخلت النتيجة».</p>
  <figure><img src="img/151-astm-order-results.png" alt=""><figcaption><span class="fn">الشكل 128</span>الطلب LAB-000034 بعد وصول نتائج المحلل: بانتظار الاعتماد.</figcaption></figure>
  <h3>أجهزة نقطة الرعاية بجانب السرير (POCT1-A)</h3>
  <p>جهاز قياس السكر يُستعمل بجانب السرير، ثم يوضع في قاعدته فيرسل ما قاسه. وليس لهذا القياس طلب مسبق في المختبر، لذلك ينشئه النظام عند وصوله: يجد المريض برقم ملفه، ثم إقامته الجارية، ثم تحليل المختبر الذي يقرأ رموز الجهاز. ويُفضَّل التحليل الذي في رمزه POC، أي تحليل نقطة الرعاية. فيُطلب على الإقامة، ويُضاف ثمنه إلى فاتورتها، ويُسجَّل سحب العينة بجانب السرير، ثم تُدخل النتيجة، وتنتظر الاعتماد على مرحلتين كغيرها.</p>
  <p>وتُجرَّب الرسالة بزر <b>اختبار رسالة</b> كذلك، فيظهر المريض والتحليل الذي سيُطلب: «الرسالة تذكر MRN-100003 ← LAB-POCGLU: وستُسجّل عليه».</p>
  <figure><img src="img/152-poct-test-message.png" alt=""><figcaption><span class="fn">الشكل 129</span>اختبار رسالة POCT1-A: المريض والتحليل الذي سيُطلب، والسكر 11.2 مقروء.</figcaption></figure>
  <p>وفي التجربة الحية أرسل محاكي جهاز السكر على منفذه رسالة التعريف، ثم حالة الجهاز، ثم القياسات، ثم نهاية الإرسال، فأجاب النظام كل رسالة بأنه قبلها، ثم أنهى الاتصال. وصار الطلب LAB-000036 «سكر الدم الشعري (نقطة الرعاية)» بنتيجة 11.2 مليمول/لتر، وهي مرتفعة عن المعدل 3.9 إلى 7.8 فعليها علامة H. وفي سجل العينة الطلب والسحب والاستلام وإدخال النتيجة، كلها في الدقيقة نفسها.</p>
  <figure><img src="img/153-poct-order-result.png" alt=""><figcaption><span class="fn">الشكل 130</span>الطلب LAB-000036 الذي أنشأه جهاز السكر: النتيجة مرتفعة وبانتظار الاعتماد.</figcaption></figure>
  <p>ويظهر الطلب في <b>قائمة عمل المختبر</b> مع غيره، وبجانبه زر <b>اعتماد</b>.</p>
  <figure><img src="img/154-poct-lab-worklist.png" alt=""><figcaption><span class="fn">الشكل 131</span>قائمة عمل المختبر: طلب نقطة الرعاية أول القائمة بانتظار الاعتماد.</figcaption></figure>
  <p>ولا يُسجَّل كل قياس على مريض:</p>
  <ul>
    <li>قياس <b>ضبط الجودة</b> (محلول المعايرة) يُحفظ في سجل الواجهة ولا يُسجَّل على أي مريض. وقد أرسله المحاكي مع قياس المريض في التجربة، فسُجِّل في السجل وحده.</li>
    <li>ويُرفض القياس ويُذكر السبب في سجل الواجهة إذا لم يوجد مريض برقم الملف، أو لم يكن المريض منوَّمًا، أو لم يوجد تحليل يقرأ كل رموز الجهاز.</li>
    <li>والقياس الذي وصل من قبل لا يُسجَّل مرة ثانية.</li>
  </ul>
  <aside class="values"><h4>القيم المستخدمة</h4><dl>
    <dt>محلل ASTM</dt><dd>ASTM-HEM-1 «محلل الدم (ASTM)» · المنفذ 2576 (محلي)</dd>
    <dt>طلبات ASTM</dt><dd>LAB-000034 و LAB-000035 · صورة دم كاملة</dd>
    <dt>جهاز السكر</dt><dd>POCT-GLU-1 «أجهزة قياس السكر بجانب السرير (POCT1-A)» · المنفذ 2577 (محلي)</dd>
    <dt>التحليل</dt><dd>LAB-POCGLU · سكر الدم الشعري (نقطة الرعاية) · 2.500 د.ك · GLU mmol/L 3.9–7.8</dd>
    <dt>طلبات نقطة الرعاية</dt><dd>LAB-000036 (11.2) و LAB-000037 (6.4) · المريض MRN-100003 (بيانات اختبار)</dd>
  </dl></aside>
'''
EN = '''
  <p class="open"><span class="w">Many</span> laboratory analysers do not speak HL7 but ASTM, the analysers' language for decades. Point-of-care devices used at the bedside, such as glucose meters, blood gas and coagulation devices, speak POCT1-A. This chapter links both kinds to the system: the results arrive by themselves on the right laboratory order, then take the laboratory's own path to verification.</p>
  <h3>How a device connects</h3>
  <p>Each device gets an interface of the kind <b>Lab results</b> in <b>Diagnostics › Machine interfaces</b>, with its key, shown once when it is made. The server administrator then opens a port for the interface and sets its language: HL7, ASTM or POCT1A. The device connects to that port and works with the rights of the person the interface acts for. Every way in is explained in the <b>How a device connects</b> card at the top of the page.</p>
  <figure><img src="img/en/149-devices-guide.png" alt=""><figcaption><span class="fn">Figure 126.</span>The «How a device connects» card: the last lines cover ASTM analysers, POCT1-A devices and monitor waveforms.</figcaption></figure>
  <h3>An analyser that speaks ASTM</h3>
  <p>It starts in the laboratory as in <span class="xref" data-ref="ch31">Chapter 30</span>: the test is ordered, the specimen collected and received in the laboratory. When the analyser finishes, it sends its results with the order number. The system finds the order by its number, enters each result on the line of the analyte it reads, and answers the analyser that it has them. The result stays «Awaiting verification» until the laboratory specialist verifies it, like any result typed by hand.</p>
  <p>Before a real device is linked, its message can be tried with the <b>Test a message</b> button on the interface's row: the message is pasted and <b>Read the message</b> pressed. Each line from the device shows with what the system reads from it, and the order it would be filed on. Nothing is saved by this test.</p>
  <figure><img src="img/en/150-astm-test-message.png" alt=""><figcaption><span class="fn">Figure 127.</span>Testing an ASTM message: six lines read, the message names LAB-000034.</figcaption></figure>
  <p>In the live trial an analyser emulator sent the complete blood count of order LAB-000034 to the port. Every part of the message was accepted, the six results appeared on the order awaiting verification, and the specimen trail shows «Result entered».</p>
  <figure><img src="img/en/151-astm-order-results.png" alt=""><figcaption><span class="fn">Figure 128.</span>Order LAB-000034 after the analyser's results arrived: awaiting verification.</figcaption></figure>
  <h3>Point-of-care devices at the bedside (POCT1-A)</h3>
  <p>A glucose meter is used at the bedside, then put in its dock, where it sends what it measured. Such a test has no order waiting in the laboratory, so the system makes one when it arrives. It finds the patient by file number, then the running stay, then the laboratory test that reads the device's codes, preferring one with POC (point of care) in its code. The test is ordered on the stay, its price added to the stay bill, and the specimen recorded as collected at the bedside. The result is then entered and waits for the two-step verification like any other.</p>
  <p>The message can be tried with <b>Test a message</b> as well, showing the patient and the test it would be ordered as: "The message names MRN-100003 → LAB-POCGLU: it will be filed on it".</p>
  <figure><img src="img/en/152-poct-test-message.png" alt=""><figcaption><span class="fn">Figure 129.</span>Testing a POCT1-A message: the patient and the test to be ordered, the glucose read.</figcaption></figure>
  <p>In the live trial a glucose meter emulator sent to its port its greeting, then the device status, then the observations, then the end of the topic. The system acknowledged each, then closed the conversation. Order LAB-000037 «Capillary blood glucose (point of care)» was made with a result of 6.4 mmol/L, inside the 3.9–7.8 range. Its specimen trail shows ordered, collected, received and result entered, all in the same minute. (The Arabic trial made LAB-000036, at 11.2 mmol/L, flagged high.)</p>
  <figure><img src="img/en/153-poct-order-result.png" alt=""><figcaption><span class="fn">Figure 130.</span>The order the glucose meter made: the result awaiting verification.</figcaption></figure>
  <p>The order shows on the <b>Laboratory worklist</b> with the others, with a <b>Verify</b> button beside it.</p>
  <figure><img src="img/en/154-poct-lab-worklist.png" alt=""><figcaption><span class="fn">Figure 131.</span>The laboratory worklist: the point-of-care order at the top, awaiting verification.</figcaption></figure>
  <p>Not every measurement is filed on a patient:</p>
  <ul>
    <li>A <b>quality control</b> measurement (the control solution) is kept in the interface's log and filed on no patient. The emulator sent one with the patient's test in the trial, and it went to the log only.</li>
    <li>A measurement is refused, with the reason in the interface's log, when no patient has the file number, the patient is not admitted, or no test reads every one of the device's codes.</li>
    <li>A measurement that arrived before is not filed a second time.</li>
  </ul>
  <aside class="values"><h4>Values used</h4><dl>
    <dt>ASTM analyser</dt><dd>ASTM-HEM-1 «محلل الدم (ASTM)» · port 2576 (local)</dd>
    <dt>ASTM orders</dt><dd>LAB-000034 and LAB-000035 · complete blood count</dd>
    <dt>Glucose meter</dt><dd>POCT-GLU-1 · port 2577 (local)</dd>
    <dt>Test</dt><dd>LAB-POCGLU · capillary blood glucose (point of care) · 2.500 KWD · GLU mmol/L 3.9–7.8</dd>
    <dt>Point-of-care orders</dt><dd>LAB-000036 (11.2) and LAB-000037 (6.4) · patient MRN-100003 (test data)</dd>
  </dl></aside>
'''
