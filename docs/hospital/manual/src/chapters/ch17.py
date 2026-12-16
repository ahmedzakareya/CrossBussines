ID = 'ch17'
AR_NUM, EN_NUM, EN_NUM_TOC = 'الفصل السابع عشر', 'CHAPTER SEVENTEEN', 'Chapter 17'
AR_TITLE, EN_TITLE = 'عيادة الأسنان: الترقيم والرموز وقناة الجذر واللثة', 'The dental clinic: numbering, codes, root canals and gums'
AR_TOC, EN_TOC = 'عيادة الأسنان: الترقيم والرموز وقناة الجذر واللثة', 'The dental clinic: numbering, codes, root canals and gums'
AR_RUN, EN_RUN = 'الفصل السابع عشر · عيادة الأسنان', 'Chapter 17 · The dental clinic'
AR_PATH = 'الطريق: <b>الأسنان ← جدول الكراسي</b>، و<b>الأسنان ← مخطط الأسنان واللثة</b>، و<b>الأسنان ← خطط العلاج</b>، و<b>المالية والتأمين ← إعدادات الفوترة</b> و<b>الخدمات والأصناف</b>'
EN_PATH = 'The way: <b>Dentistry › Chair schedule</b>, <b>Dentistry › Dental &amp; perio chart</b>, <b>Dentistry › Treatment plans</b>, and <b>Finance &amp; insurance › Billing settings</b> and <b>Services &amp; items</b>'
AR = '''
  <p class="open"><span class="w">تعمل</span> عيادة الأسنان على مخطط الأسنان: صورة لكل سنّ برقمها، يُسجَّل عليها ما وُجد فيها وما خُطِّط لها وما عُمل. ويعرض هذا الفصل ثلاثة أمور تُضبط مرة ثم تُستعمل كل يوم: طريقة ترقيم الأسنان، ورمز كل إجراء عند جمعية أطباء الأسنان الأمريكية، والدليل القياسي للإجراءات الذي تبدأ به العيادة الجديدة؛ ثم ثلاثة من عمل الطبيب: سجلّ علاج قناة الجذر لسنّ واحدة من فتحه إلى حشو قنواتها، ومقارنة فحصين للثة لمعرفة ما تحسّن وما ساء، ثم مقارنة المخطط بيوم مضى.</p>
  <h3>ترقيم الأسنان</h3>
  <p>يكتب النظام رقم السنّ بالترقيم الدولي (<span class="ltr">FDI</span>) ما لم تختر العيادة غيره: فالرحى الأولى العلوية اليمنى هي <span class="ltr">16</span>. ومن <b>المالية والتأمين ← إعدادات الفوترة</b> تختار العيادة في بطاقة <b>ترقيم الأسنان</b> الترقيم الأمريكي، فتصير السنّ نفسها <span class="ltr">3</span>، أو ترقيم بالمر. وبعد الحفظ يتبع الاختيارَ كلُّ ما يعرض رقم سنّ: المخطط، وقوائم اختيار السنّ، وفحص اللثة، وحالات المعمل. أمّا المطالبة المرسلة إلى شركة التأمين فتبقى بالترقيم الدولي دائمًا، لأنه ما تقرؤه الجهة الدافعة.</p>
  <figure><img src="img/24-dental-tooth-numbering.png" alt=""><figcaption><span class="fn">الشكل 23</span>بطاقة ترقيم الأسنان في إعدادات الفوترة: الدولي، والأمريكي، وبالمر، مع مثال لكل منها.</figcaption></figure>
  <h3>رمز CDT لكل إجراء</h3>
  <p>لكل إجراء أسنان في قائمة الخدمات رمزه الداخلي، ويُضاف إليه رمز <span class="ltr">CDT</span> الذي تطلبه شركات التأمين. يُفتح الإجراء من <b>المالية والتأمين ← الخدمات والأصناف</b>، ويُكتب الرمز في بطاقة <b>إجراء أسنان</b>: الحرف <span class="ltr">D</span> وأربعة أرقام. ويقبل النظام الحرف الصغير ويحفظه كبيرًا. فإن كُتب رمز على غير هذا الشكل رُفض الحفظ، وظهر السبب بالأحمر تحت الخانة. وتحمل المطالبة هذا الرمز إلى جانب رمز الخدمة.</p>
  <aside class="values"><h4>ما يُكتب</h4><dl>
    <dt>الإجراء</dt><dd><span class="ltr">DEN-301</span> — حشوة مركّبة، سطح واحد</dd>
    <dt>رمز CDT</dt><dd><span class="ltr">d2391</span>، ويُحفظ <span class="ltr">D2391</span></dd>
    <dt>رمز مرفوض</dt><dd><span class="ltr">x12</span>: «رمز CDT هو الحرف D وأربعة أرقام، مثل D2391»</dd>
  </dl></aside>
  <figure><img src="img/25-dental-cdt-code.png" alt=""><figcaption><span class="fn">الشكل 24</span>بطاقة إجراء الأسنان لحشوة مركّبة من سطح واحد، ورمزها <span class="ltr">D2391</span> تحت المدة على الكرسي.</figcaption></figure>
  <h3>الإجراءات القياسية</h3>
  <p>لا تبدأ العيادة الجديدة من قائمة فارغة. ففي <b>الأسنان ← جدول الكراسي</b> زرّ <b>الإجراءات القياسية</b>، يفتح دليلًا من واحد وخمسين إجراءً مرتّبة في أبوابها: التشخيص، والوقاية، والترميم، وعلاج العصب، واللثة، والتعويضات، والجراحة. ولكل إجراء رمزه ومدته على الكرسي وطريقة تنفيذه. تختار العيادة ما تقدّمه، وتكتب لكل إجراء سعره، ثم تضيفها معًا. والإجراء الموجود في القائمة من قبل يظهر معلَّمًا ولا يُختار مرة أخرى، والإجراء المختار بلا سعر يُرفض ويُقال ذلك تحت سطره.</p>
  <figure><img src="img/26-dental-standard-procedures.png" alt=""><figcaption><span class="fn">الشكل 25</span>نافذة الإجراءات القياسية: الفحص الدوري (<span class="ltr">D0120</span>) موجود في القائمة من قبل، وما بعده ينتظر سعره.</figcaption></figure>
  <h3>سجلّ علاج قناة الجذر</h3>
  <p>يُفتح مخطط المريض من <b>الأسنان ← مخطط الأسنان واللثة</b>، ثم يُضغط على السنّ، فتظهر لوحتها وفيها زرّ <b>سجلّ علاج قناة الجذر</b>. يبدأ العلاج بتشخيصين: تشخيص اللبّ وتشخيص ما حول الذروة، بمصطلحات الجمعية الأمريكية لعلاج الجذور. وعند فتحه يضع النظام القنوات المعتادة لتلك السنّ؛ فللرحى السفلية ثلاث: الأنسية الدهليزية (<span class="ltr">MB</span>)، والأنسية اللسانية (<span class="ltr">ML</span>)، والوحشية (<span class="ltr">D</span>). وتضيف الطبيبة ما تجده زائدًا، كقناة أنسية دهليزية ثانية، أو تحذف ما ليس في السنّ.</p>
  <p>ثم تُقاس كل قناة في الزيارات: طول العمل بالمليمتر بدقة العُشر، والنقطة المرجعية، وكيف عُرف الطول (بمحدِّد الذروة أو بالأشعة أو بهما)، والمبرد الرئيسي بمقاسه واستدقاقه، ويُكتب كما يكتبه الأطباء: <span class="ltr">25/.06</span>. ويُحفظ كل سطر وحده، ويسأل النظام قبل كل حفظ. فإن جاوز الطول ما بين خمسة وخمسة وثلاثين مليمترًا، رُفض وقيل السبب تحت سطر القناة نفسها.</p>
  <aside class="values"><h4>القيم المستعملة</h4><dl>
    <dt>المريض</dt><dd>محمود سعيد عثمان (بيانات اختبار) · <span class="ltr">MRN-100023</span></dd>
    <dt>التشخيص</dt><dd>التهاب لبّ غير قابل للتراجع مصحوب بأعراض · التهاب ذروي مصحوب بأعراض</dd>
    <dt>السنّان <span class="ltr">46</span> و<span class="ltr">37</span></dt><dd><span class="ltr">MB 21.5 mm · 25/.06 | ML 21 mm · 25/.04 | D 22.5 mm · 30/.06</span></dd>
    <dt>الحشو</dt><dd>التكثيف العمودي الدافئ · <span class="ltr">AH Plus</span></dd>
  </dl></aside>
  <figure><img src="img/27-dental-root-canal-open.png" alt=""><figcaption><span class="fn">الشكل 26</span>علاج قناة الجذر للسنّ <span class="ltr">37</span> أثناء العمل: قيست القنوات الثلاث، والعلاج مفتوح ينتظر الحشو.</figcaption></figure>
  <p>ولا تُحشى القنوات إلا إذا كان لكل قناة طول عملها ومبردها الرئيسي؛ وإلا رُفض الحشو وقيل ذلك تحت خانة طريقة الحشو. وعند الحشو تُختار الطريقة وتُكتب مادة الإحكام، فيُغلق العلاج ولا يُعدَّل بعد ذلك، وينتقل إلى <b>علاجات سابقة</b>. وتظهر السنّ على المخطط معالَجةَ العصب داخل الجذر، إلا إذا كان العلاج جزءًا من خطة علاج، فيعلّمها إتمامُ سطر الخطة مع فاتورته. وإن توقّف العلاج قبل الحشو، لإحالة أو خلع، كُتب سببه وأُغلق كذلك.</p>
  <figure><img src="img/28-dental-root-canal-on-the-chart.png" alt=""><figcaption><span class="fn">الشكل 27</span>السنّ <span class="ltr">46</span> بعد حشو قنواتها: لوحتها تذكر علاج العصب منجزًا هنا.</figcaption></figure>
  <figure><img src="img/29-dental-root-canal-filled.png" alt=""><figcaption><span class="fn">الشكل 28</span>العلاج المحشوّ في «علاجات سابقة»: القنوات الثلاث بأطوالها ومبارده، وطريقة الحشو ومادة الإحكام.</figcaption></figure>
  <h3>مقارنة فحوص اللثة</h3>
  <p>يُسجَّل فحص اللثة من تبويب <b>مخطط اللثة</b> في مخطط المريض: ستة مواضع لكل سنّ، فيها عمق الجيب والانحسار والنزف، ويحسب النظام فقد الارتباط بجمعهما. وتحت الفكّ السفلي بطاقة <b>مقارنة فحوص اللثة</b>، تضع فحصين جنبًا إلى جنب: آخر فحص والذي قبله، ويمكن اختيار أي فحصين آخرين. وتعرض لكل فحص متوسط عمق الجيب، ومتوسط فقد الارتباط، ونسبة النزف عند السبر، وعدد الجيوب بعمق خمسة مليمترات فأكثر، والأسنان المتحرّكة، ومعها الفرق: الزيادة بالأحمر لأنها سوء، والنقص بالأزرق.</p>
  <p>ثم تسرد المواضع التي تغيّر فيها عمق الجيب أو فقد الارتباط بمليمترين أو أكثر، وهو الحدّ الذي يتجاوز خطأ السبر المعتاد: ما ساء أولًا، ثم ما تحسّن. فإن زاد أحد المقياسين ونقص الآخر عُدّ الموضع ساء. والسنّ التي سُبرت في فحص واحد فقط تُذكر تحت الجدول ولا تُقارن. والمقارنة قراءة فقط، لا تحفظ شيئًا. وإن اختير الفحص نفسه في الجهتين رُفضت المقارنة، وظهر السبب بالأحمر تحت الخانة.</p>
  <aside class="values"><h4>القيم المستعملة</h4><dl>
    <dt>الفحصان</dt><dd><span class="ltr">2026-09-15</span> و<span class="ltr">2026-12-10</span>، ستّ أسنان في كل منهما</dd>
    <dt>النتيجة</dt><dd>متوسط عمق الجيب من <span class="ltr">3.8</span> إلى <span class="ltr">3.1</span> مم، والنزف من <span class="ltr">39%</span> إلى <span class="ltr">8%</span>، والجيوب العميقة من <span class="ltr">9</span> إلى <span class="ltr">1</span></dd>
    <dt>المواضع</dt><dd>موضع واحد ساء: السنّ <span class="ltr">36</span> الدهليزي، وتسعة تحسّنت</dd>
  </dl></aside>
  <figure><img src="img/30-dental-perio-compare.png" alt=""><figcaption><span class="fn">الشكل 29</span>مقارنة فحصين للثة: الأرقام قبل وبعد مع الفرق، ثم الموضع الذي ساء والمواضع التي تحسّنت.</figcaption></figure>
  <h3>مقارنة المخطط بيوم مضى</h3>
  <p>في أعلى مخطط المريض خانة <b>المخطط في تاريخ</b>. يُختار فيها يوم مضى، فيُرسم المخطط كما كان في نهاية ذلك اليوم، للقراءة فقط: العلامات المسجّلة حتى ذلك اليوم، كلٌّ بالحال التي كانت عليها حينئذ. وتحت ذلك بطاقة <b>ما تغيّر في المخطط من ذلك اليوم إلى اليوم</b>، فيها كل علامة اختلف حالها بين اليومين، سنًّا سنًّا: علامة أُضيفت بعده، أو علامة تغيّرت حالها، كعمل كان مخطّطًا فنُفّذ، أو علامة أُزيلت من المخطط لأنها سُجّلت خطأً. ولكل منها حالها في ذلك اليوم وحالها اليوم وتاريخ التغيّر. أمّا العلامة التي سُجّلت ثم أُزيلت بين اليومين فلا تظهر، لأنها لم تغيّر شيئًا بين المخططين.</p>
  <figure><img src="img/31-dental-chart-compare.png" alt=""><figcaption><span class="fn">الشكل 30</span>المخطط كما كان في <span class="ltr">2026-12-15</span>، وما تغيّر بعده: علاج العصب في السنّين <span class="ltr">46</span> و<span class="ltr">47</span> أُضيف في <span class="ltr">2026-12-16</span>.</figcaption></figure>
  <h3>البدائل في خطة العلاج</h3>
  <p>قد يكون للعمل الواحد أكثر من طريق: علاج عصب الضرس أو خلعه، حشوة أو تاج. تُفتح الخطة من <b>الأسنان ← خطط العلاج</b>، وفي كل مرحلة تنتظر قرار المريض زر <b>اقتراح بديل</b>. يطلب الزر اسم البديل بالعربية ثم بالإنجليزية، فتظهر مرحلة جديدة عليها علامة «الخيار <span class="ltr">B</span>»، وتُضاف إليها أعمالها كما تُضاف إلى أي مرحلة. وللاختيار الواحد أربعة خيارات على الأكثر.</p>
  <p>الخيار الأول هو الموصى به: يدخل في المجاميع حتى يختار المريض، أما البديل فلا يدخل فيها إلا إذا اختاره. فإذا قبل المريض خيارًا، عند الاستقبال بتوقيعه أو من بوابة المرضى، استُبعدت الخيارات الأخرى في الحفظ نفسه، وظهرت عليها علامة «استُبعد: اختير خيار آخر»، وأُزيلت علاماتها من مخطط الأسنان. والاستبعاد ليس رفضًا للعلاج، فلا يُنقص نسبة قبول الخطط.</p>
  <p>وإذا حاول أحدٌ قبول خيار بعد أن اختار المريض غيره، رُفض الحفظ وظهر السبب بالأحمر تحت أزرار المرحلة: «اختار المريض خيارًا آخر من قبل». ويرى المريض في البوابة الخيارات نفسها بعلاماتها، مع سطر يشرح أن قبول خيار يستبعد غيره. أما استمارة المطالبة المطبوعة فلا تذكر إلا خيارًا واحدًا لكل اختيار، فتتفق أسطرها مع إجماليها.</p>
  <aside class="values"><h4>القيم المستعملة</h4><dl>
    <dt>الخطة</dt><dd><span class="ltr">TP-2026-0005</span> · محمود سعيد عثمان (بيانات اختبار)</dd>
    <dt>الضرس <span class="ltr">36</span></dt><dd>علاج عصب (الخيار <span class="ltr">A</span>، <span class="ltr">152.000</span>) أو خلع (الخيار <span class="ltr">B</span>، <span class="ltr">23.750</span>): لم يُختر بعد</dd>
    <dt>الضرس <span class="ltr">25</span></dt><dd>حشوة مركّبة <span class="ltr">MO</span> (الخيار <span class="ltr">A</span>، استُبعد) أو تاج زركونيا (الخيار <span class="ltr">B</span>، قُبل، <span class="ltr">209.000</span>)</dd>
  </dl></aside>
  <figure><img src="img/32-dental-plan-options.png" alt=""><figcaption><span class="fn">الشكل 31</span>اختيار مفتوح للضرس <span class="ltr">36</span>: علاج العصب هو الخيار <span class="ltr">A</span> الموصى به، والخلع بديل <span class="ltr">B</span> لا يدخل في المجاميع إلا إذا اختاره المريض.</figcaption></figure>
  <figure><img src="img/33-dental-plan-option-chosen.png" alt=""><figcaption><span class="fn">الشكل 32</span>اختيار تمّ للضرس <span class="ltr">25</span>: قبل المريض التاج (الخيار <span class="ltr">B</span>)، فاستُبعدت الحشوة (الخيار <span class="ltr">A</span>).</figcaption></figure>
  <h3>ملاحظة الزيارة حسب الإجراء</h3>
  <p>لكل عمل في عيادة الأسنان ملاحظته: الحشوة، وعلاج العصب، والجراحة، واللثة، والتركيبات، والزراعة، والوقاية. تُضاف القوالب السبعة مرة واحدة من <b>الأسنان ← جدول الكراسي</b> بزر <b>قوالب ملاحظات الأسنان</b>، ويظهر الزر للمدير ما دامت القوالب غير موجودة. فإذا وصل المريض أو جلس على الكرسي، ظهر على موعده زر <b>ملاحظة الزيارة</b>، فيسأل النظام قبل أن يفتح الزيارة، ثم يفتحها على قالب الإجراء المحجوز وحده: حشوة السنّ تفتح ملاحظة الحشوة، وما سواها من القوالب يبقى في قائمة <b>إضافة نموذج</b> لمن احتاجه.</p>
  <p>والحقول المطلوبة في كل قالب عليها نجمة حمراء، ويُرفض حفظ الملاحظة من دونها، ويظهر السبب تحت الحقل نفسه. ولا يظهر الزر على موعد لم يصل صاحبه بعد، ولا على زيارة انتهت.</p>
  <aside class="values"><h4>القيم المستعملة</h4><dl>
    <dt>الموعد</dt><dd>محمود سعيد عثمان (بيانات اختبار) · الكرسي <span class="ltr">1</span> · د. أحمد زكريا · <span class="ltr">2026-12-16 21:30</span></dd>
    <dt>الإجراء</dt><dd>حشوة تجميلية من سطحين للسنّ <span class="ltr">24</span></dd>
    <dt>الملاحظة</dt><dd>ملاحظة الحشوة: التخدير الموضعي، والعزل، وعمق التسوس، ومادة الحشو، وفحص الإطباق</dd>
  </dl></aside>
  <figure><img src="img/34-dental-visit-note-button.png" alt=""><figcaption><span class="fn">الشكل 33</span>موعد المريض على الكرسي <span class="ltr">1</span> بعد وصوله، وعليه زر «ملاحظة الزيارة».</figcaption></figure>
  <figure><img src="img/35-dental-restoration-note.png" alt=""><figcaption><span class="fn">الشكل 34</span>الزيارة مفتوحة على ملاحظة الحشوة، والحقول المطلوبة عليها نجمة حمراء.</figcaption></figure>
'''
EN = '''
  <p class="open"><span class="w">The</span> dental clinic works on the tooth chart: a picture of every tooth by its number, on which what was found, what is planned and what was done are recorded. This chapter shows three things that are set once and then used every day: how the teeth are numbered, each procedure's code from the American Dental Association, and the standard catalogue a new clinic starts from; then three parts of the dentist's own work: the root canal record of one tooth, from opening it to filling its canals, the comparison of two perio exams, to see what improved and what got worse, and the chart compared with a past day.</p>
  <h3>Tooth numbering</h3>
  <p>The system writes a tooth's number in the international notation (FDI) unless the clinic chooses another: the upper right first molar is 16. Under <b>Finance &amp; insurance › Billing settings</b>, the <b>Tooth numbering</b> card lets the clinic choose the American (Universal) numbering, in which the same tooth is 3, or Palmer notation. Once saved, everything that shows a tooth number follows the choice: the chart, the tooth pickers, the perio exam, the lab cases. A claim sent to the insurer stays in FDI, always, because that is what the payer reads.</p>
  <figure><img src="img/en/24-dental-tooth-numbering.png" alt=""><figcaption><span class="fn">Figure 23.</span>The tooth numbering card in the billing settings: FDI, Universal and Palmer, each with an example.</figcaption></figure>
  <h3>A CDT code on each procedure</h3>
  <p>Each dental procedure in the service list has the hospital's own code, and beside it the CDT code that insurers ask for. The procedure is opened from <b>Finance &amp; insurance › Services &amp; items</b>, and the code is typed on its <b>Dental procedure</b> card: the letter D and four digits. A lower-case letter is accepted and saved in capitals. A code of any other shape is refused, and the reason shows in red under the field. The claim carries this code beside the service code.</p>
  <aside class="values"><h4>What is typed</h4><dl>
    <dt>The procedure</dt><dd>DEN-301 — composite filling, one surface</dd>
    <dt>CDT code</dt><dd>d2391, saved as D2391</dd>
    <dt>A refused code</dt><dd>x12: “A CDT code is the letter D and four digits, e.g. D2391”</dd>
  </dl></aside>
  <figure><img src="img/en/25-dental-cdt-code.png" alt=""><figcaption><span class="fn">Figure 24.</span>The dental procedure card of a one-surface composite filling, its code D2391 under the chair time.</figcaption></figure>
  <h3>The standard procedures</h3>
  <p>A new clinic does not start from an empty list. Under <b>Dentistry › Chair schedule</b>, the <b>Standard procedures</b> button opens a catalogue of fifty-one procedures in their sections: diagnostic, preventive, restorative, endodontic, periodontal, prosthetic and surgical. Each comes with its code, its chair time and how it is done. The clinic ticks what it offers, gives each its price, and adds them together. A procedure already in the list is marked and cannot be ticked again, and a ticked procedure with no price is refused under its own row.</p>
  <figure><img src="img/en/26-dental-standard-procedures.png" alt=""><figcaption><span class="fn">Figure 25.</span>The standard procedures window: the periodic evaluation (D0120) is already in the catalogue, the rest wait for their price.</figcaption></figure>
  <h3>The root canal record</h3>
  <p>The patient's chart opens from <b>Dentistry › Dental &amp; perio chart</b>; a tap on a tooth shows its panel, with the <b>Root canal record</b> button. The treatment opens with two diagnoses: the pulp's, and the tissues' round the root tip, in the American Association of Endodontists' terms. On opening, the system lays out the canals that tooth usually has; a lower molar has three: mesio-buccal (MB), mesio-lingual (ML) and distal (D). The dentist adds what they find beyond them, such as a second mesio-buccal canal, or removes one the tooth does not have.</p>
  <p>Each canal is then measured over the visits: the working length in millimetres to a tenth, the reference point, how the length was found (apex locator, radiograph, or both), and the master file with its size and taper, written as dentists write it: 25/.06. Each row is saved on its own, and the system asks before every save. A length outside five to thirty-five millimetres is refused, with the reason under that canal's own row.</p>
  <aside class="values"><h4>The values used</h4><dl>
    <dt>The patient</dt><dd>Mahmoud Saeed Osman (test data) · MRN-100023</dd>
    <dt>Diagnosis</dt><dd>Symptomatic irreversible pulpitis · symptomatic apical periodontitis</dd>
    <dt>Teeth 46 and 37</dt><dd>MB 21.5 mm · 25/.06 | ML 21 mm · 25/.04 | D 22.5 mm · 30/.06</dd>
    <dt>Filling</dt><dd>Warm vertical compaction · AH Plus</dd>
  </dl></aside>
  <figure><img src="img/en/27-dental-root-canal-open.png" alt=""><figcaption><span class="fn">Figure 26.</span>The root canal treatment of tooth 37 under way: the three canals measured, the treatment still open, waiting to be filled.</figcaption></figure>
  <p>The canals are filled only once every canal has its working length and master file; otherwise the filling is refused, with the reason under the method. To fill, the method is chosen and the sealer written; the treatment then closes, is no longer edited, and moves to <b>Earlier treatments</b>. The tooth shows on the chart as root-canal treated, unless the treatment belongs to a treatment plan, in which case completing the plan's line marks it, together with its bill. A treatment stopped before filling, for a referral or an extraction, records why and closes the same way.</p>
  <figure><img src="img/en/28-dental-root-canal-on-the-chart.png" alt=""><figcaption><span class="fn">Figure 27.</span>Tooth 46 after its canals were filled: its panel shows the root canal as done here.</figcaption></figure>
  <figure><img src="img/en/29-dental-root-canal-filled.png" alt=""><figcaption><span class="fn">Figure 28.</span>The filled treatment under “Earlier treatments”: the three canals with their lengths and files, the method and the sealer.</figcaption></figure>
  <h3>Comparing perio exams</h3>
  <p>A perio exam is recorded from the <b>Periodontal chart</b> tab of the patient's chart: six sites per tooth, each with its pocket depth, recession and bleeding, and the system adds the first two to give the attachment loss. Under the lower arch, the <b>Compare perio exams</b> card sets two exams side by side: the latest and the one before it, or any other two. For each exam it shows the mean pocket depth, the mean attachment loss, bleeding on probing, the pockets of five millimetres or more and the mobile teeth, with the change between them: a rise in red, because a rise is worse, a fall in blue.</p>
  <p>It then lists the sites whose pocket or attachment loss moved by two millimetres or more, the threshold beyond ordinary probing error: the sites that got worse first, then those that improved. When one measure rose and the other fell, the site counts as worse. A tooth probed in only one of the two exams is named under the table, not compared. The comparison only reads; it saves nothing. Choosing the same exam on both sides is refused, with the reason in red under the field.</p>
  <aside class="values"><h4>The values used</h4><dl>
    <dt>The two exams</dt><dd>2026-09-15 and 2026-12-10, six teeth each</dd>
    <dt>The result</dt><dd>mean pocket depth 3.8 → 3.1 mm, bleeding 39% → 8%, deep pockets 9 → 1</dd>
    <dt>The sites</dt><dd>one worse, tooth 36 buccal; nine better</dd>
  </dl></aside>
  <figure><img src="img/en/30-dental-perio-compare.png" alt=""><figcaption><span class="fn">Figure 29.</span>Two perio exams compared: the figures before and after with the change, then the site that got worse and those that improved.</figcaption></figure>
  <h3>The chart against a past day</h3>
  <p>At the top of the patient's chart is the <b>Chart as of…</b> field. Choosing a past day draws the chart as it stood at the end of that day, read-only: the marks recorded by then, each in the state it had then. Under it, the card <b>What changed on the chart from that day to today</b> lists every mark whose state differs between the two days, tooth by tooth: a mark added since, a mark whose state moved, such as planned work now done, or a mark taken off the chart because it was recorded in error. Each shows its state on that day, its state today and the date of the change. A mark recorded and taken off between the two days is not listed, because it changed nothing between the two charts.</p>
  <figure><img src="img/en/31-dental-chart-compare.png" alt=""><figcaption><span class="fn">Figure 30.</span>The chart as it stood on 2026-12-15, and what changed since: the root canals of teeth 46 and 47, added on 2026-12-16.</figcaption></figure>
  <h3>Alternatives in a treatment plan</h3>
  <p>One piece of work can often be done more than one way: a root canal or an extraction, a filling or a crown. The plan opens from <b>Dentistry › Treatment plans</b>, and each phase still waiting for the patient's decision has an <b>Offer an alternative</b> button. It asks for the alternative's name in Arabic, then in English, and a new phase appears marked “Option B”; its work is added as for any phase. One choice has at most four options.</p>
  <p>The first option is the recommended one: it counts in the totals until the patient chooses. An alternative counts only if the patient chooses it. Once the patient accepts an option, at the desk with a signature or in the patient portal, the other options are set aside in the same save: they are marked “Set aside: another option was chosen”, and their marks leave the dental chart. Setting an option aside is not a refusal of treatment, so it does not lower the case acceptance rate.</p>
  <p>If someone tries to accept an option after the patient has chosen another, the save is refused and the reason shows in red under the phase's buttons: “The patient has already chosen another option”. In the portal the patient sees the same options with their letters, with a line explaining that accepting one sets the others aside. The printed claim form names one option per choice, so its lines always add up to its total.</p>
  <aside class="values"><h4>The values used</h4><dl>
    <dt>The plan</dt><dd>TP-2026-0005 · Mahmoud Saeed Osman (test data)</dd>
    <dt>Tooth 36</dt><dd>root canal (option A, 152.000) or extraction (option B, 23.750): not chosen yet</dd>
    <dt>Tooth 25</dt><dd>composite MO (option A, set aside) or zirconia crown (option B, accepted, 209.000)</dd>
  </dl></aside>
  <figure><img src="img/en/32-dental-plan-options.png" alt=""><figcaption><span class="fn">Figure 31.</span>An open choice for tooth 36: the root canal is the recommended option A; the extraction is alternative B, counted only if the patient chooses it.</figcaption></figure>
  <figure><img src="img/en/33-dental-plan-option-chosen.png" alt=""><figcaption><span class="fn">Figure 32.</span>A choice made for tooth 25: the patient accepted the crown (option B), so the filling (option A) was set aside.</figcaption></figure>
  <h3>A visit note for each procedure</h3>
  <p>Each kind of dental work has its own note: restoration, root canal, oral surgery, periodontal, prosthetic, implant and preventive. The seven templates are added once, under <b>Dentistry › Chair schedule</b>, with the <b>Dental note templates</b> button, which a manager sees only while the templates are missing. Once the patient has arrived or is in the chair, their appointment shows a <b>Visit note</b> button. The system asks before opening the visit, then opens it on the booked procedure's template alone: a filling opens the restoration note, and the other templates stay in the <b>Add a template</b> list for whoever needs them.</p>
  <p>Required fields carry a red star; the note is not saved without them, and the reason shows under the field itself. The button does not show on an appointment whose patient has not arrived, nor on a finished visit.</p>
  <aside class="values"><h4>The values used</h4><dl>
    <dt>The appointment</dt><dd>Mahmoud Saeed Osman (test data) · chair 1 · Dr Ahmed Zakarya · 2026-12-16 21:30</dd>
    <dt>The procedure</dt><dd>two-surface composite filling, tooth 24</dd>
    <dt>The note</dt><dd>Restoration note: local anaesthesia, isolation, caries depth, filling material, occlusion checked</dd>
  </dl></aside>
  <figure><img src="img/en/34-dental-visit-note-button.png" alt=""><figcaption><span class="fn">Figure 33.</span>The patient's appointment on chair 1 after arrival, with its “Visit note” button.</figcaption></figure>
  <figure><img src="img/en/35-dental-restoration-note.png" alt=""><figcaption><span class="fn">Figure 34.</span>The visit opened on the restoration note; required fields carry a red star.</figcaption></figure>
'''
